using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
    private readonly ILogger _logger;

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
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>
    /// Lists every file in the pool.
    /// </summary>
    /// <returns>The entries, or none while offline.</returns>
    public IReadOnlyList<PoolEntry> List() => IsOnline() ? _index.Load().Entries.ToList() : Array.Empty<PoolEntry>();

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
            _index.Update(i =>
            {
                i.Marker = _marker;
                i.Entries.RemoveAll(e => e.FileId == entry.FileId);
                i.Entries.Add(entry);
            });
            return true;
        }
    }

    /// <summary>
    /// Notes a read, for removal order.
    /// </summary>
    /// <param name="fileId">The File ID read.</param>
    /// <param name="nowUtc">The time.</param>
    public void Read(string fileId, DateTime nowUtc) =>
        _index.UpdateIf(i =>
        {
            var entry = i.Entries.FirstOrDefault(e => e.FileId == fileId);
            if (entry is null)
            {
                return false;
            }

            entry.LastReadUtc = nowUtc;
            return true;
        });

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
            var entry = _index.Load().Entries.FirstOrDefault(e => e.FileId == fileId);
            if (entry is null)
            {
                return false;
            }

            TryDelete(FilePath(entry.FileId, entry.Extension));
            _index.Update(i => i.Entries.RemoveAll(e => e.FileId == fileId));
            return true;
        }
    }

    /// <summary>
    /// Clears part files cut short and pool files the index does not list. Nothing is touched while offline.
    /// </summary>
    public void Tidy()
    {
        if (!IsOnline())
        {
            return;
        }

        lock (_lock)
        {
            var known = _index.Load().Entries.Select(e => Safe(e.FileId) + e.Extension).ToHashSet(StringComparer.Ordinal);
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

    private string FilePath(string fileId, string extension) => Path.Combine(_root, Safe(fileId) + extension);

    private static string Safe(string fileId) => FileNameSanitizer.Sanitize(fileId);

    private void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException ex)
        {
            _logger.LogWarning("Could not delete the pool file {Path}: {Reason}", path, ex.Message);
        }
    }
}
