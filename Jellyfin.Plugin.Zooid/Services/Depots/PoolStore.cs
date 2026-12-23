using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Jellyfin.Plugin.Zooid.Configuration;
using Jellyfin.Plugin.Zooid.Models.Depots;
using Microsoft.Extensions.Logging;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.Depots;

/// <summary>
/// The pool cache: files held for other servers, in their own folder with their own index, apart from the link cache.
/// A marker file ties the folder to its drive, so an unplugged drive reads as Storage offline, never as an empty pool.
/// </summary>
public sealed class PoolStore
{
    /// <summary>The pool's folder inside the cache location.</summary>
    public const string FolderName = "zooid-pool";

    /// <summary>The marker file's name inside the pool's folder.</summary>
    public const string MarkerFile = "zooid-pool.id";

    /// <summary>The index file's name inside the pool's folder.</summary>
    public const string IndexFile = "index.json";

    /// <summary>How a file being filled is named until it is whole and checked.</summary>
    public const string PartExtension = ".part";

    private readonly object _lock = new();
    private readonly string _root;
    private readonly string _marker;
    private readonly JsonFileStore<PoolIndex> _index;
    private readonly object _heldLock = new();
    private readonly Dictionary<string, DateTime> _reads = new(StringComparer.Ordinal);
    private PoolIndex? _held;
    private (DateTime Written, long Length) _heldStamp;
    private readonly ILogger _logger;

    /// <summary>
    /// How often the time a file was last read is written to the disk while it is played. A player asks for a range every few
    /// seconds, and this stays below <see cref="DepotRunner.PlayingWindow"/>, so a file in play still reads as played after a restart.
    /// </summary>
    public static readonly TimeSpan ReadWriteEvery = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Initializes a new instance of the <see cref="PoolStore"/> class.
    /// </summary>
    /// <param name="location">The cache location, which holds the pool's folder.</param>
    /// <param name="marker">The marker saved in config, or empty to make one.</param>
    /// <param name="logger">Writes log entries.</param>
    public PoolStore(string location, string marker, ILogger logger)
    {
        ArgumentException.ThrowIfNullOrEmpty(location);
        ArgumentNullException.ThrowIfNull(marker);
        ArgumentNullException.ThrowIfNull(logger);
        _root = Path.Combine(location, FolderName);
        _marker = marker;
        _index = new JsonFileStore<PoolIndex>(Path.Combine(_root, IndexFile), logger);
        _logger = logger;
    }

    /// <summary>Gets the pool's folder.</summary>
    public string Root => _root;

    /// <summary>
    /// Writes the marker the first time the pool is set up, and gives it back to save in config.
    /// </summary>
    /// <returns>The marker.</returns>
    public string SetUp()
    {
        lock (_lock)
        {
            Directory.CreateDirectory(_root);
            var path = Path.Combine(_root, MarkerFile);
            if (File.Exists(path))
            {
                return File.ReadAllText(path).Trim();
            }

            var marker = _marker.Length > 0 ? _marker : SecretCompare.NewTokenHex(16);
            AtomicFile.WriteOnce(path, marker);
            return marker;
        }
    }

    /// <summary>
    /// Gets a value indicating whether the pool was set up, which the first Sync content run with a pool share does.
    /// </summary>
    public bool IsSetUp => _marker.Length > 0;

    /// <summary>
    /// Checks whether the pool's drive is here: the marker file exists and matches config.
    /// </summary>
    /// <returns><c>true</c> when the pool may fill, drop, and report.</returns>
    public bool IsOnline()
    {
        if (_marker.Length == 0)
        {
            return false;
        }

        var path = Path.Combine(_root, MarkerFile);
        try
        {
            return File.Exists(path) && string.Equals(File.ReadAllText(path).Trim(), _marker, StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Lists every file in the pool.
    /// </summary>
    /// <returns>The entries, or none while offline.</returns>
    public IReadOnlyList<PoolEntry> List() => IsOnline() ? Entries() : Array.Empty<PoolEntry>();

    /// <summary>
    /// Gets how much the pool holds.
    /// </summary>
    /// <returns>The bytes.</returns>
    public long UsedBytes() => List().Sum(e => e.Size);

    /// <summary>
    /// Gets the path of a whole file, or null when the pool does not hold it.
    /// </summary>
    /// <param name="fileId">The File ID.</param>
    /// <returns>The path, or null.</returns>
    public string? PathFor(string fileId)
    {
        var entry = List().FirstOrDefault(e => e.FileId == fileId);
        if (entry is null)
        {
            return null;
        }

        var path = FilePath(entry.FileId, entry.Extension);
        return File.Exists(path) && new FileInfo(path).Length == entry.Size ? path : null;
    }

    /// <summary>
    /// Gets where a fill writes before it is whole.
    /// </summary>
    /// <param name="fileId">The File ID being filled.</param>
    /// <returns>The part file's path.</returns>
    public string PartPathFor(string fileId) => Path.Combine(_root, Safe(fileId) + PartExtension);

    /// <summary>
    /// Moves a checked part file into the pool and records it.
    /// </summary>
    /// <param name="entry">The file's entry.</param>
    /// <returns><c>true</c> when it is in the pool.</returns>
    public bool Complete(PoolEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (!IsOnline())
        {
            return false;
        }

        lock (_lock)
        {
            var part = PartPathFor(entry.FileId);
            if (!File.Exists(part) || new FileInfo(part).Length != entry.Size)
            {
                return false;
            }

            File.Move(part, FilePath(entry.FileId, entry.Extension), overwrite: true);
            Change(i =>
            {
                i.Marker = _marker;
                i.Entries.RemoveAll(e => e.FileId == entry.FileId);
                i.Entries.Add(entry);
                i.Kept.RemoveAll(k => k.FileId == entry.FileId);
                return true;
            });
            return true;
        }
    }

    /// <summary>
    /// Notes a read, for removal order. It counts at once, and is written to the disk at most every <see cref="ReadWriteEvery"/>.
    /// </summary>
    /// <param name="fileId">The File ID read.</param>
    /// <param name="nowUtc">The time.</param>
    public void Read(string fileId, DateTime nowUtc)
    {
        lock (_heldLock)
        {
            if (Index().Entries.Find(e => e.FileId == fileId) is not { } entry)
            {
                return;
            }

            _reads[fileId] = nowUtc;
            if (entry.LastReadUtc is { } written && nowUtc >= written && nowUtc - written < ReadWriteEvery)
            {
                return;
            }

            // Every change writes the reads noted since the last one, so there is nothing else to set.
            Change(_ => true);
        }
    }

    /// <summary>
    /// Drops a file. Nothing is dropped while offline.
    /// </summary>
    /// <param name="fileId">The File ID.</param>
    /// <returns><c>true</c> when it was dropped.</returns>
    public bool Remove(string fileId)
    {
        if (!IsOnline())
        {
            return false;
        }

        lock (_lock)
        {
            var entry = Index().Entries.FirstOrDefault(e => e.FileId == fileId);
            if (entry is null)
            {
                return false;
            }

            TryDelete(FilePath(entry.FileId, entry.Extension));
            Change(i => i.Entries.RemoveAll(e => e.FileId == fileId) > 0);
            return true;
        }
    }

    /// <summary>
    /// Drops every file of a title. Nothing is dropped while offline.
    /// </summary>
    /// <param name="titleId">The title.</param>
    /// <returns>How many files were dropped.</returns>
    public int RemoveTitle(string titleId) =>
        List().Where(e => string.Equals(e.TitleId, titleId, StringComparison.Ordinal)).Count(e => Remove(e.FileId));

    /// <summary>
    /// Records each held title's score and reason from the last plan, which order what goes first when room is needed.
    /// </summary>
    /// <param name="titles">The score and reason of each title, by title key. A title not named keeps what it had.</param>
    public void Rate(IReadOnlyDictionary<string, (double Score, PoolReason Reason)> titles)
    {
        ArgumentNullException.ThrowIfNull(titles);
        if (!IsOnline())
        {
            return;
        }

        Change(i =>
        {
            var changed = false;
            foreach (var entry in i.Entries)
            {
                if (titles.TryGetValue(entry.TitleId, out var rated) && (entry.Score != rated.Score || entry.Reason != rated.Reason))
                {
                    entry.Score = rated.Score;
                    entry.Reason = rated.Reason;
                    changed = true;
                }
            }

            return changed;
        });
    }

    /// <summary>
    /// Keeps the titles this server links, which its holdings tell other holders so they plan only what this one can fill.
    /// </summary>
    /// <param name="titleIds">The title IDs.</param>
    public void SetLinkable(IEnumerable<string> titleIds)
    {
        ArgumentNullException.ThrowIfNull(titleIds);
        var list = titleIds.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (IsOnline())
        {
            Change(i =>
            {
                if (i.Linkable.SequenceEqual(list, StringComparer.Ordinal))
                {
                    return false;
                }

                i.Linkable = list;
                return true;
            });
        }
    }

    /// <summary>
    /// Gets the titles this server links, from its last plan.
    /// </summary>
    /// <returns>The title IDs.</returns>
    public IReadOnlyList<string> Linkable() => IsOnline() ? Index().Linkable.ToList() : Array.Empty<string>();

    /// <summary>
    /// Gets when the pool last swapped in a film and a series.
    /// </summary>
    /// <returns>The two times, or null for one that never happened.</returns>
    public (DateTime? Film, DateTime? Series) SwapTimes()
    {
        if (!IsOnline())
        {
            return (null, null);
        }

        var index = Index();
        return (index.LastFilmSwapUtc, index.LastSeriesSwapUtc);
    }

    /// <summary>
    /// Records a swap, which starts the wait before the next of its kind.
    /// </summary>
    /// <param name="series">Whether a series was swapped in, rather than a film.</param>
    /// <param name="nowUtc">The time.</param>
    public void NoteSwap(bool series, DateTime nowUtc)
    {
        if (!IsOnline())
        {
            return;
        }

        Change(i =>
        {
            if (series)
            {
                i.LastSeriesSwapUtc = nowUtc;
            }
            else
            {
                i.LastFilmSwapUtc = nowUtc;
            }

            return true;
        });
    }

    /// <summary>
    /// Keeps a part file that Monthly data cut short, so the tidy leaves it and a later fill picks up where it stopped.
    /// </summary>
    /// <param name="part">The part file's fill.</param>
    public void KeepPart(PoolPart part)
    {
        ArgumentNullException.ThrowIfNull(part);
        if (!IsOnline())
        {
            return;
        }

        Change(i =>
        {
            i.Marker = _marker;
            i.Kept.RemoveAll(k => k.FileId == part.FileId);
            i.Kept.Add(part);
            return true;
        });
    }

    /// <summary>
    /// Lists the part files kept while Monthly data is used up.
    /// </summary>
    /// <returns>The kept fills, or none while offline.</returns>
    public IReadOnlyList<PoolPart> KeptParts() => IsOnline() ? Index().Kept.ToList() : Array.Empty<PoolPart>();

    /// <summary>
    /// Deletes a part file and forgets it was kept.
    /// </summary>
    /// <param name="fileId">The File ID being filled.</param>
    public void DropPart(string fileId)
    {
        ArgumentNullException.ThrowIfNull(fileId);
        lock (_lock)
        {
            TryDelete(PartPathFor(fileId));
            if (IsOnline())
            {
                Change(i => i.Kept.RemoveAll(k => k.FileId == fileId) > 0);
            }
        }
    }

    /// <summary>
    /// Deletes every kept part file whose title is not among those still to fill, since no fill would pick it up.
    /// </summary>
    /// <param name="titleIds">The titles this run fills.</param>
    /// <returns>How many part files were deleted.</returns>
    public int DropKeptPartsExcept(IReadOnlySet<string> titleIds)
    {
        ArgumentNullException.ThrowIfNull(titleIds);
        var gone = KeptParts().Where(k => !titleIds.Contains(k.TitleId)).ToList();
        foreach (var part in gone)
        {
            DropPart(part.FileId);
        }

        return gone.Count;
    }

    /// <summary>
    /// Gets what fills in progress hold on the disk, which count toward the budget before they are whole.
    /// </summary>
    /// <returns>The bytes of every part file.</returns>
    public long PartBytes()
    {
        try
        {
            return Directory.Exists(_root) ? Directory.EnumerateFiles(_root, "*" + PartExtension).Sum(p => new FileInfo(p).Length) : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    /// <summary>
    /// Settles the pool's marker when settings are saved from the page, which never sets it. A pool turned off or moved
    /// loses its marker, so it is set up again when next on.
    /// </summary>
    /// <param name="incoming">The settings being saved.</param>
    /// <param name="stored">The settings already stored.</param>
    /// <param name="locationBefore">The cache location under the stored settings.</param>
    /// <param name="locationAfter">The cache location under the incoming settings.</param>
    /// <returns>The cache location whose pool is to be emptied, or null when the pool stays.</returns>
    public static string? SettleOnSave(PluginConfiguration incoming, PluginConfiguration stored, string locationBefore, string locationAfter)
    {
        ArgumentNullException.ThrowIfNull(incoming);
        ArgumentNullException.ThrowIfNull(stored);
        incoming.PoolMarker = stored.PoolMarker;
        if (!stored.IsHolder || (incoming.IsHolder && string.Equals(locationBefore, locationAfter, StringComparison.Ordinal)))
        {
            return null;
        }

        incoming.PoolMarker = string.Empty;
        return locationBefore;
    }

    /// <summary>
    /// Empties the pool's folder under a cache location, marker and index included, and removes the folder.
    /// The folder is the pool's alone, so every file in it goes.
    /// </summary>
    /// <param name="location">The cache location that holds the pool's folder.</param>
    public static void WipeFolder(string location)
    {
        if (string.IsNullOrWhiteSpace(location))
        {
            return;
        }

        var root = Path.Combine(location, FolderName);
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Clears part files cut short and pool files the index does not list. A part file kept while Monthly data is used up
    /// stays, and a kept part whose file is gone is forgotten. Nothing is touched while offline.
    /// </summary>
    public void Tidy()
    {
        if (!IsOnline())
        {
            return;
        }

        lock (_lock)
        {
            Change(i => i.Kept.RemoveAll(k => !File.Exists(PartPathFor(k.FileId))) > 0);
            var index = Index();
            var known = index.Entries.Select(e => Safe(e.FileId) + e.Extension)
                .Concat(index.Kept.Select(k => Safe(k.FileId) + PartExtension))
                .ToHashSet(StringComparer.Ordinal);
            foreach (var file in Directory.EnumerateFiles(_root))
            {
                var name = Path.GetFileName(file);
                if (name is MarkerFile or IndexFile || known.Contains(name))
                {
                    continue;
                }

                TryDelete(file);
            }
        }
    }

    /// <summary>
    /// Gets the index from memory, read again only when the file on the disk is not the one last read.
    /// What it holds is never changed, only replaced.
    /// </summary>
    private PoolIndex Index()
    {
        lock (_heldLock)
        {
            // The stamp is taken before the read, so a write in between is seen next time.
            var file = new FileInfo(Path.Combine(_root, IndexFile));
            var stamp = file.Exists ? (file.LastWriteTimeUtc, file.Length) : default;
            if (_held is null || stamp != _heldStamp)
            {
                _held = _index.Load();
                _heldStamp = stamp;
            }

            return _held;
        }
    }

    /// <summary>Lists the entries, each with its last read, written to the disk or not.</summary>
    private List<PoolEntry> Entries()
    {
        lock (_heldLock)
        {
            return Index().Entries
                .Select(e => _reads.TryGetValue(e.FileId, out var read) && read != e.LastReadUtc ? ReadAt(e, read) : e)
                .ToList();
        }
    }

    /// <summary>Changes the index on the disk, and writes the reads noted since the last change with it.</summary>
    private void Change(Func<PoolIndex, bool> change)
    {
        lock (_heldLock)
        {
            _index.UpdateIf(i =>
            {
                if (!change(i))
                {
                    return false;
                }

                foreach (var entry in i.Entries)
                {
                    if (_reads.Remove(entry.FileId, out var read))
                    {
                        entry.LastReadUtc = read;
                    }
                }

                _reads.Clear();
                return true;
            });
            _held = null;
        }
    }

    private static PoolEntry ReadAt(PoolEntry entry, DateTime readUtc) => new()
    {
        FileId = entry.FileId,
        TitleId = entry.TitleId,
        FromServerId = entry.FromServerId,
        SourceItemId = entry.SourceItemId,
        Size = entry.Size,
        Extension = entry.Extension,
        FilledUtc = entry.FilledUtc,
        LastReadUtc = readUtc,
        Score = entry.Score,
        Reason = entry.Reason
    };

    private string FilePath(string fileId, string extension) => Path.Combine(_root, Safe(fileId) + extension);

    private static string Safe(string fileId) => FileNameSanitizer.Sanitize(fileId);

    private void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Could not delete the pool file {Path}: {Reason}", path, ex.Message);
        }
    }
}
