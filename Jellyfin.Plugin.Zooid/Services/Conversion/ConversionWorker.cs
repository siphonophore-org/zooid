using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Configuration;
using Jellyfin.Plugin.Zooid.Models.Conversion;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using Jellyfin.Plugin.Zooid.Services.ContentSync.Downloads;
using Jellyfin.Plugin.Zooid.Services.Files;
using Jellyfin.Plugin.Zooid.Utilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.Conversion;

/// <summary>
/// Converts the files other servers ask for, one at a time, and keeps each until it is downloaded.
/// A server that stops asking loses its place, so nothing is converted for a server that left.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class ConversionWorker : StolonWorker
{
    /// <summary>The folder converted files are kept in, inside the download folder.</summary>
    public const string FolderName = "converted";

    /// <summary>The most files one server may have waiting or ready.</summary>
    public const int MostPerPeer = 200;

    /// <summary>How long after a server last asked its file may still be started.</summary>
    private static readonly TimeSpan StartWithin = TimeSpan.FromMinutes(2);

    /// <summary>How long a running conversion goes on with nobody asking for it.</summary>
    private static readonly TimeSpan RunWithin = TimeSpan.FromMinutes(15);

    private static readonly TimeSpan WaitingKept = TimeSpan.FromHours(1);
    private static readonly TimeSpan ReadyKept = TimeSpan.FromHours(24);
    private static readonly TimeSpan FailedKept = TimeSpan.FromMinutes(10);

    private readonly IPluginConfigurationManager _configManager;
    private readonly IConversionRunner _runner;
    private readonly ILogger<ConversionWorker> _logger;
    private readonly TimeProvider _time;
    private readonly Dictionary<string, Job> _jobs = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();
    private bool _cleaned;
    private Task _running = Task.CompletedTask;

    /// <summary>Initializes a new instance of the <see cref="ConversionWorker"/> class.</summary>
    /// <param name="configManager">Says whether files are converted, where they are kept, and how many.</param>
    /// <param name="runner">Converts one file.</param>
    /// <param name="logger">Writes what was converted and what failed.</param>
    /// <param name="time">The clock waiting files run out by.</param>
    public ConversionWorker(IPluginConfigurationManager configManager, IConversionRunner runner, ILogger<ConversionWorker> logger, TimeProvider time)
        : base(logger, time)
    {
        ArgumentNullException.ThrowIfNull(configManager);
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(time);
        _configManager = configManager;
        _runner = runner;
        _logger = logger;
        _time = time;
    }

    /// <summary>Gets the conversion that runs now, or a finished task when none does.</summary>
    public Task Running => _running;

    /// <inheritdoc />
    protected override TimeSpan? Interval => TimeSpan.FromSeconds(5);

    private string Folder => Path.Combine(_configManager.GetTempDownloadPath(), FolderName);

    /// <summary>
    /// Answers a server that wants a file in a format, and keeps the file's place in the queue while it waits.
    /// </summary>
    /// <param name="peerId">The server that asks.</param>
    /// <param name="source">The file, as the library knows it.</param>
    /// <param name="wish">The format, already checked.</param>
    /// <returns>How far the file is.</returns>
    public ConversionAnswer Ask(string peerId, ConversionSource source, ConversionWish wish)
    {
        ArgumentException.ThrowIfNullOrEmpty(peerId);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(wish);
        var file = new FileInfo(source.Path);
        if (!ConversionFeature.Offered(_configManager.Configuration) || !file.Exists)
        {
            return new ConversionAnswer { State = ConversionState.Original };
        }

        var id = IdOf(source.Path, file.Length, file.LastWriteTimeUtc.Ticks, wish);
        var now = _time.GetUtcNow();
        lock (_lock)
        {
            if (!_jobs.TryGetValue(id, out var job))
            {
                // Streams the library does not know yet are read when the file's turn comes.
                if (source.Streams.Count > 0 && ConversionPlanner.Plan(source, wish) is null)
                {
                    return new ConversionAnswer { State = ConversionState.Original, SourceSize = file.Length };
                }

                // A place past the limit is given once an earlier file is done or no longer asked about, and the server asks again until then.
                if (_jobs.Values.Count(j => j.Askers.Contains(peerId)) >= MostPerPeer && !GiveUpPlace(peerId, now))
                {
                    return new ConversionAnswer { State = ConversionState.Queued, SourceSize = file.Length };
                }

                job = new Job(id, source with { Size = file.Length }, file.LastWriteTimeUtc, wish) { FirstAsked = now };
                _jobs[id] = job;
            }

            job.Askers.Add(peerId);
            job.LastAsked = now;
            Wake();
            return job.Answer();
        }
    }

    /// <summary>Counts the files being converted or waiting for it.</summary>
    /// <returns>The number of files.</returns>
    public int Busy()
    {
        lock (_lock)
        {
            return _jobs.Values.Count(j => j.State is ConversionState.Queued or ConversionState.Working);
        }
    }

    /// <summary>Finds a converted file a server asked for, and keeps it while the server reads it.</summary>
    /// <param name="peerId">The server that reads it.</param>
    /// <param name="itemId">The item the file was converted from.</param>
    /// <param name="conversionId">The converted file's id.</param>
    /// <returns>The file, or null when that server has no such file.</returns>
    public ConvertedFile? Find(string peerId, Guid itemId, string conversionId)
    {
        ArgumentNullException.ThrowIfNull(conversionId);
        lock (_lock)
        {
            if (!_jobs.TryGetValue(conversionId, out var job) || job.Source.ItemId != itemId || !job.Askers.Contains(peerId)
                || job.State != ConversionState.Ready || job.Pieces is null || !File.Exists(job.Output))
            {
                return null;
            }

            job.LastAsked = _time.GetUtcNow();
            return new ConvertedFile(job.Output, job.Pieces);
        }
    }

    /// <summary>Notes that a server no longer needs a converted file, which is deleted when no other server waits for it.</summary>
    /// <param name="peerId">The server that is done with it.</param>
    /// <param name="itemId">The item the file was converted from.</param>
    /// <param name="conversionId">The converted file's id.</param>
    public void Release(string peerId, Guid itemId, string conversionId)
    {
        ArgumentNullException.ThrowIfNull(conversionId);
        lock (_lock)
        {
            if (_jobs.TryGetValue(conversionId, out var job) && job.Source.ItemId == itemId && job.Askers.Remove(peerId) && job.Askers.Count == 0)
            {
                Drop(job);
            }
        }
    }

    /// <summary>Gets the id of a file in a format, the same for every server that asks for it.</summary>
    /// <param name="path">The source file.</param>
    /// <param name="size">Its size.</param>
    /// <param name="modifiedTicks">When it was last written.</param>
    /// <param name="wish">The format.</param>
    /// <returns>The id.</returns>
    public static string IdOf(string path, long size, long modifiedTicks, ConversionWish wish)
    {
        ArgumentNullException.ThrowIfNull(wish);
        var text = string.Join('\n', path, size.ToString(CultureInfo.InvariantCulture), modifiedTicks.ToString(CultureInfo.InvariantCulture), wish.Key());
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)).AsSpan(0, 16));
    }

    /// <summary>Drops what nobody waits for, and starts the next file when none is being converted.</summary>
    /// <param name="cancellationToken">Stops the conversion that is started.</param>
    public void Advance(CancellationToken cancellationToken)
    {
        if (!_cleaned)
        {
            CleanFolder();
            _cleaned = true;
        }

        Job? next = null;
        lock (_lock)
        {
            var now = _time.GetUtcNow();
            var offered = ConversionFeature.Offered(_configManager.Configuration);
            foreach (var job in _jobs.Values.Where(j => !offered || now - j.LastAsked > KeptFor(j.State)).ToList())
            {
                Drop(job);
            }

            if (!offered || !_running.IsCompleted
                || _jobs.Values.Where(j => j.State == ConversionState.Ready).Sum(j => j.Size) >= _configManager.Configuration.ConvertedStorageGb * ByteSize.Gigabyte)
            {
                return;
            }

            next = _jobs.Values.Where(j => j.State == ConversionState.Queued && now - j.LastAsked <= StartWithin).OrderBy(j => j.FirstAsked).FirstOrDefault();
            if (next is null)
            {
                return;
            }

            next.State = ConversionState.Working;
            next.Stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _running = Task.Run(() => RunAsync(next, next.Stop.Token), CancellationToken.None);
        }
    }

    /// <inheritdoc />
    protected override Task RunOnceAsync(CancellationToken cancellationToken)
    {
        Advance(cancellationToken);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
        lock (_lock)
        {
            foreach (var job in _jobs.Values.ToList())
            {
                Drop(job);
            }
        }

        await _running.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static TimeSpan KeptFor(ConversionState state) => state switch
    {
        ConversionState.Working => RunWithin,
        ConversionState.Ready => ReadyKept,
        ConversionState.Failed => FailedKept,
        _ => WaitingKept
    };

    /// <summary>Converts one file and keeps the outcome. It never throws, since nothing waits for it.</summary>
    private async Task RunAsync(Job job, CancellationToken cancellationToken)
    {
        var name = FormatUtilities.SanitizeForLog(Path.GetFileName(job.Source.Path));
        try
        {
            await ConvertAsync(job, cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("Converted {File} from {Before} to {After} in {Elapsed}", name, FormatUtilities.FormatBytes(job.Source.Size), FormatUtilities.FormatBytes(job.Size), _time.GetUtcNow() - job.Started);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug("Stopped converting {File}, since no server waits for it", name);
            Delete(job.Output);
        }
        // Every other failure is the file's own, and is told to the server that asked.
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not convert {File}", name);
            Delete(job.Output);
            lock (_lock)
            {
                job.Reason = ReasonText.Of(ex);
                job.State = ConversionState.Failed;
                job.LastAsked = _time.GetUtcNow();
            }
        }
        finally
        {
            Wake();
        }
    }

    /// <summary>Reads the file, converts it, checks the result, and hashes it.</summary>
    private async Task ConvertAsync(Job job, CancellationToken cancellationToken)
    {
        job.Started = _time.GetUtcNow();
        var source = await _runner.ProbeAsync(job.Source.ItemId, job.Source.Path, job.Source.IsAudio, cancellationToken).ConfigureAwait(false);
        if (ConversionPlanner.Plan(source, job.Wish, _runner.Hardware) is not { } plan)
        {
            lock (_lock)
            {
                job.State = ConversionState.Original;
            }

            return;
        }

        Directory.CreateDirectory(Folder);
        job.Output = Path.Combine(Folder, job.Id + plan.Extension);
        using var held = await DiskSpaceService.ReserveForFileAsync(job.Output, plan.EstimatedBytes, _configManager.Configuration.MinimumFreeDiskSpaceGb, cancellationToken).ConfigureAwait(false)
            ?? throw new ReasonIOException(TranslationKeys.ConversionNoRoom);
        var progress = new SharePart(job, source.RunTime);
        await MakeAsync(job.Output, source, plan, progress, cancellationToken).ConfigureAwait(false);
        var now = new FileInfo(source.Path);
        if (!now.Exists || now.Length != job.Source.Size || now.LastWriteTimeUtc != job.Modified)
        {
            throw new ReasonIOException(TranslationKeys.ConversionSourceChanged);
        }

        PieceList pieces;
        var stream = new FileStream(job.Output, FileMode.Open, FileAccess.Read, FileShare.Read, PieceList.PieceSize, FileOptions.SequentialScan | FileOptions.Asynchronous);
        await using (stream.ConfigureAwait(false))
        {
            pieces = await PieceList.HashAsync(stream, cancellationToken).ConfigureAwait(false);
        }

        lock (_lock)
        {
            cancellationToken.ThrowIfCancellationRequested();
            job.Pieces = pieces;
            job.Size = pieces.Size;
            job.State = ConversionState.Ready;
            job.LastAsked = _time.GetUtcNow();
        }
    }

    /// <summary>Makes the converted file: on video hardware when this server has any, then in software, then without Dolby Vision.</summary>
    private async Task MakeAsync(string output, ConversionSource source, ConversionPlan plan, IProgress<TimeSpan> progress, CancellationToken cancellationToken)
    {
        var name = FormatUtilities.SanitizeForLog(Path.GetFileName(source.Path));
        if (plan.Hardware is { } hardware)
        {
            try
            {
                await TryAsync(hardware.Input, hardware.Arguments).ConfigureAwait(false);
                return;
            }
            catch (IOException ex)
            {
                _logger.LogDebug(ex, "Converting {File} again in software", name);
            }
        }

        try
        {
            await TryAsync([], plan.Arguments).ConfigureAwait(false);
        }
        catch (IOException ex) when (plan.Fallback is not null)
        {
            _logger.LogDebug(ex, "Converting {File} again without Dolby Vision", name);
            await TryAsync([], plan.Fallback).ConfigureAwait(false);
        }

        async Task TryAsync(IReadOnlyList<string> before, IReadOnlyList<string> arguments)
        {
            await _runner.ConvertAsync(source.Path, output, before, arguments, progress, cancellationToken).ConfigureAwait(false);

            // A source that ends early can leave a short file behind with no error from ffmpeg.
            var made = await _runner.ProbeAsync(source.ItemId, output, source.IsAudio, cancellationToken).ConfigureAwait(false);
            if (!SameLength(source.RunTime, made.RunTime))
            {
                throw new ReasonIOException(TranslationKeys.ConversionWrongLength);
            }
        }
    }

    /// <summary>Says whether two run times are the same within two seconds or one percent. An unknown run time passes.</summary>
    /// <param name="wanted">The source's run time.</param>
    /// <param name="made">The converted file's run time.</param>
    /// <returns><c>true</c> when they match.</returns>
    public static bool SameLength(TimeSpan wanted, TimeSpan made)
        => wanted <= TimeSpan.Zero || (made > TimeSpan.Zero && Math.Abs((wanted - made).TotalSeconds) <= Math.Max(2, wanted.TotalSeconds / 100));

    /// <summary>Takes a server off the waiting file it asked about longest ago, so the files it still asks about get a turn. Called under the lock.</summary>
    /// <returns><c>true</c> when a place came free. A file asked about lately keeps its place.</returns>
    private bool GiveUpPlace(string peerId, DateTimeOffset now)
    {
        var stale = _jobs.Values.Where(j => j.State == ConversionState.Queued && j.Askers.Contains(peerId) && now - j.LastAsked > StartWithin).MinBy(j => j.LastAsked);
        if (stale is null)
        {
            return false;
        }

        stale.Askers.Remove(peerId);
        if (stale.Askers.Count == 0)
        {
            Drop(stale);
        }

        return true;
    }

    /// <summary>Forgets a file, stops it when it is being converted, and deletes what was made. Called under the lock.</summary>
    private void Drop(Job job)
    {
        _jobs.Remove(job.Id);
        if (job.State == ConversionState.Working)
        {
            job.Stop?.Cancel();
            return;
        }

        Delete(job.Output);
    }

    /// <summary>Deletes a converted file, which can wait for the next start when it is still being read.</summary>
    private void Delete(string path)
    {
        try
        {
            if (path.Length > 0)
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Could not delete the converted file {Path}", FormatUtilities.SanitizeForLog(path));
        }
    }

    /// <summary>Deletes what an earlier run of the server left, since nothing remembers what it was made for.</summary>
    private void CleanFolder()
    {
        try
        {
            foreach (var path in Directory.Exists(Folder) ? Directory.EnumerateFiles(Folder).Where(IsOurs).ToList() : new List<string>())
            {
                Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Could not clean the folder of converted files");
        }
    }

    /// <summary>Says whether a file's name is one this queue gives.</summary>
    private static bool IsOurs(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        return name.Length == 32 && name.All(char.IsAsciiHexDigitLower);
    }

    /// <summary>One file in one format.</summary>
    private sealed class Job(string id, ConversionSource source, DateTime modified, ConversionWish wish)
    {
        public string Id { get; } = id;

        public ConversionSource Source { get; } = source;

        public DateTime Modified { get; } = modified;

        public ConversionWish Wish { get; } = wish;

        public HashSet<string> Askers { get; } = new(StringComparer.OrdinalIgnoreCase);

        public ConversionState State { get; set; } = ConversionState.Queued;

        public DateTimeOffset FirstAsked { get; init; }

        public DateTimeOffset LastAsked { get; set; }

        public DateTimeOffset Started { get; set; }

        public string Output { get; set; } = string.Empty;

        public long Size { get; set; }

        public double Progress { get; set; }

        public PieceList? Pieces { get; set; }

        public string? Reason { get; set; }

        public CancellationTokenSource? Stop { get; set; }

        /// <summary>Describes the file to a server that asks.</summary>
        public ConversionAnswer Answer() => new()
        {
            State = State,
            Id = State == ConversionState.Original ? null : Id,
            Size = Size,
            SourceSize = Source.Size,
            Extension = State == ConversionState.Ready ? Path.GetExtension(Output) : null,
            Progress = Progress,
            Reason = Reason
        };
    }

    /// <summary>Turns the run time written into a share of the whole.</summary>
    private sealed class SharePart(Job job, TimeSpan whole) : IProgress<TimeSpan>
    {
        public void Report(TimeSpan value) => job.Progress = whole > TimeSpan.Zero ? Math.Clamp(value / whole, 0, 1) : 0;
    }
}
