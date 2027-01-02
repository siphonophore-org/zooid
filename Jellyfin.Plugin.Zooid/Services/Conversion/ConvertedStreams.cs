using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.Conversion;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using Jellyfin.Plugin.Zooid.Services.ContentSync.Downloads;
using Jellyfin.Plugin.Zooid.Services.Files;
using Jellyfin.Plugin.Zooid.Utilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Siphonophore.Stolon;
using static Jellyfin.Plugin.Zooid.Services.Conversion.AudioPlanner;

namespace Jellyfin.Plugin.Zooid.Services.Conversion;

/// <summary>
/// Converts videos while other servers stream them. Each video is cut into segments of the same length, so a viewer
/// can start anywhere, and ffmpeg runs from the segment asked for until nobody asks for more.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class ConvertedStreams : StolonWorker
{
    /// <summary>How many seconds each segment plays. Jellyfin starts its own segments at multiples of it.</summary>
    public const int SegmentSeconds = 3;

    /// <summary>The number that asks for a track's header in place of a segment.</summary>
    public const int Header = -1;

    /// <summary>The folder segments are kept in, inside the download folder.</summary>
    public const string FolderName = "converted-streams";

    /// <summary>How far past the last segment made a viewer may ask and still wait for the running ffmpeg.</summary>
    private const int WaitAhead = 10;

    /// <summary>How many segments behind the viewer are kept for a short jump back.</summary>
    private const int KeptBehind = 40;

    private static readonly TimeSpan RunKept = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan StreamKept = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan FailedKept = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(50);

    private readonly IPluginConfigurationManager _configManager;
    private readonly IConversionRunner _runner;
    private readonly ILogger<ConvertedStreams> _logger;
    private readonly TimeProvider _time;
    private readonly object _lock = new();
    private readonly Dictionary<string, Job> _jobs = new(StringComparer.Ordinal);
    private bool _cleaned;

    /// <summary>Initializes a new instance of the <see cref="ConvertedStreams"/> class.</summary>
    /// <param name="configManager">Says how many streams are converted at once.</param>
    /// <param name="runner">Runs ffmpeg.</param>
    /// <param name="logger">Writes what went wrong.</param>
    /// <param name="time">Tells the time.</param>
    public ConvertedStreams(IPluginConfigurationManager configManager, IConversionRunner runner, ILogger<ConvertedStreams> logger, TimeProvider time)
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

    /// <inheritdoc />
    protected override TimeSpan? Interval => TimeSpan.FromSeconds(5);

    private string Folder => Path.Combine(_configManager.GetTempDownloadPath(), FolderName);

    /// <summary>Opens a converted stream for a viewer. Nothing is converted until the first segment is asked for.</summary>
    /// <param name="peerId">The server the viewer is on.</param>
    /// <param name="viewerId">The opaque ID of the viewer.</param>
    /// <param name="source">The file, as the library knows it.</param>
    /// <param name="wish">The format, already checked.</param>
    /// <returns>The stream, or an answer with no ID when the original is streamed.</returns>
    public ConvertedStreamAnswer Open(string peerId, string viewerId, ConversionSource source, ConversionWish wish)
    {
        ArgumentException.ThrowIfNullOrEmpty(peerId);
        ArgumentException.ThrowIfNullOrEmpty(viewerId);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(wish);
        var config = _configManager.Configuration;
        var file = new FileInfo(source.Path);
        if (!ConversionFeature.StreamsOffered(config) || !file.Exists)
        {
            return new ConvertedStreamAnswer();
        }

        if (ConversionPlanner.PlanStream(source, wish, _runner.Hardware) is not { } plan)
        {
            return new ConvertedStreamAnswer { Fits = true };
        }

        var text = string.Join('\n', peerId, viewerId, ConversionWorker.IdOf(source.Path, file.Length, file.LastWriteTimeUtc.Ticks, wish));
        var id = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)).AsSpan(0, 16));
        var now = _time.GetUtcNow();
        lock (_lock)
        {
            if (!_jobs.TryGetValue(id, out var job))
            {
                // A viewer who picks another video gives up the place the last one held.
                var others = _jobs.Values.Where(j => !j.Failed && now - j.LastAsked < RunKept && !(j.PeerId == peerId && j.ViewerId == viewerId)).Select(j => (j.PeerId, j.ViewerId)).Distinct().Count();
                if (others >= config.ConvertMaxStreams)
                {
                    return new ConvertedStreamAnswer();
                }

                job = new Job(id, peerId, viewerId, source, plan, Path.Combine(Folder, id));
                _jobs[id] = job;
            }

            job.LastAsked = now;
            return job.Failed ? new ConvertedStreamAnswer() : new ConvertedStreamAnswer { StreamId = id, RunTimeTicks = source.RunTime.Ticks, Streams = plan.Streams.ToList() };
        }
    }

    /// <summary>Counts the videos being converted for someone who watches now.</summary>
    /// <returns>The number of videos.</returns>
    public int Busy()
    {
        var now = _time.GetUtcNow();
        lock (_lock)
        {
            return _jobs.Values.Count(j => !j.Failed && now - j.LastAsked < RunKept);
        }
    }

    /// <summary>Opens one segment of one track, and waits while it is made.</summary>
    /// <param name="peerId">The server that asks.</param>
    /// <param name="viewerId">The viewer it asks for.</param>
    /// <param name="itemId">The item streamed.</param>
    /// <param name="streamId">The stream's ID.</param>
    /// <param name="track">The track, counted from the video at 0.</param>
    /// <param name="segment">The segment, or <see cref="Header"/>.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    /// <returns>The file, which the caller disposes, or null when there is no such segment or it could not be made.</returns>
    public async Task<FileStream?> OpenSegmentAsync(string peerId, string viewerId, Guid itemId, string streamId, int track, int segment, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(streamId);
        Job? job;
        lock (_lock)
        {
            if (!_jobs.TryGetValue(streamId, out job) || job.PeerId != peerId || job.ViewerId != viewerId || job.Source.ItemId != itemId
                || track < 0 || track >= job.Plan.Tracks.Count || segment < Header || segment >= job.Segments)
            {
                return null;
            }

            job.LastAsked = _time.GetUtcNow();
        }

        // Every reader opens the header and the first segment before it jumps to where the viewer is.
        if (segment <= 0 && OpenFile(job.KeptPath(track, segment)) is { } kept)
        {
            return kept;
        }

        var run = await RunForAsync(job, track, segment, cancellationToken).ConfigureAwait(false);
        while (run is not null)
        {
            var ended = run.Work.IsCompleted;
            if (segment == Header ? run.Latest(track) >= 0 || ended : File.Exists(run.PathOf(track, segment)) || ended)
            {
                var made = File.Exists(run.PathOf(track, segment));
                if (track == 0 && made ? job.Sends(run) : made || run.OnHardware == job.OnHardware)
                {
                    return segment <= 0 ? Keep(job, run, track, segment) : OpenFile(run.PathOf(track, segment));
                }

                run = await RunForAsync(job, track, segment, cancellationToken).ConfigureAwait(false);
                continue;
            }

            await Task.Delay(Poll, _time, cancellationToken).ConfigureAwait(false);
        }

        return null;
    }

    /// <summary>Stops what nobody watches, and deletes the segments every viewer is past.</summary>
    /// <returns>A task that ends when what was stopped has ended.</returns>
    public async Task SweepAsync()
    {
        if (!_cleaned)
        {
            _cleaned = true;
            Delete(Folder);
        }

        var now = _time.GetUtcNow();
        var offered = ConversionFeature.StreamsOffered(_configManager.Configuration);
        List<Job> jobs;
        List<Job> gone;
        lock (_lock)
        {
            gone = _jobs.Values.Where(j => !offered || now - j.LastAsked > (j.Failed ? FailedKept : StreamKept)).ToList();
            gone.ForEach(j => _jobs.Remove(j.Id));
            jobs = _jobs.Values.ToList();
        }

        foreach (var job in gone)
        {
            await StopAsync(job).ConfigureAwait(false);
            Delete(job.Folder);
        }

        foreach (var job in jobs)
        {
            if (now - job.LastAsked > RunKept)
            {
                await StopAsync(job).ConfigureAwait(false);
            }
            else if (job.Run is { } run)
            {
                run.Prune(job.LastSegment - KeptBehind, _logger);
            }
        }
    }

    /// <summary>Builds the ffmpeg command line that makes every track's segments from one segment on.</summary>
    /// <param name="input">The file to read.</param>
    /// <param name="folder">The folder that gets one folder for each track.</param>
    /// <param name="plan">How each track is converted.</param>
    /// <param name="first">The first segment to make.</param>
    /// <param name="onHardware">Whether the picture is converted on video hardware.</param>
    /// <returns>Every argument, in order.</returns>
    public static IReadOnlyList<string> CommandLine(string input, string folder, StreamPlan plan, int first, bool onHardware = false)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var start = first * SegmentSeconds;
        var all = new List<string>();
        var hardware = onHardware ? plan.Hardware : null;

        // A little faster than playback after the first minute, so a viewer who stops early wastes little work.
        all.Put("-nostdin", "-y", "-hide_banner", "-loglevel", "error", "-readrate", "1.5", "-readrate_initial_burst", "60");
        all.AddRange(hardware?.Input ?? []);
        if (start > 0)
        {
            all.Put("-ss", Text(start));
        }

        all.Put("-i", "file:" + input, "-copyts", "-start_at_zero");
        for (var track = 0; track < plan.Tracks.Count; track++)
        {
            var to = Path.Combine(folder, Text(track));
            all.AddRange(track == 0 && hardware is not null ? hardware.Arguments : plan.Tracks[track]);
            if (track == 0)
            {
                // ffmpeg counts this time from the first picture it reads, also after a jump.
                all.Put("-force_key_frames", "expr:gte(t,n_forced*" + Text(SegmentSeconds) + ")");
            }

            all.Put("-map_metadata", "-1", "-map_chapters", "-1", "-avoid_negative_ts", "disabled", "-max_muxing_queue_size", "4096");
            all.Put("-f", "hls", "-hls_time", Text(SegmentSeconds), "-hls_playlist_type", "vod", "-hls_flags", "temp_file", "-hls_segment_type", "fmp4");
            all.Put("-hls_segment_options", "movflags=+frag_discont", "-hls_fmp4_init_filename", "init.mp4", "-start_number", Text(first));
            all.Put("-hls_segment_filename", Path.Combine(to, "%d.m4s"), Path.Combine(to, "list.m3u8"));
        }

        return all;
    }

    /// <inheritdoc />
    protected override Task RunOnceAsync(CancellationToken cancellationToken) => SweepAsync();

    /// <inheritdoc />
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
        List<Job> jobs;
        lock (_lock)
        {
            jobs = _jobs.Values.ToList();
            _jobs.Clear();
        }

        await Task.WhenAll(jobs.Select(StopAsync)).ConfigureAwait(false);
        Delete(Folder);
    }

    /// <summary>Gets the run that makes a segment, after starting one there when the running one never will.</summary>
    private async Task<Run?> RunForAsync(Job job, int track, int segment, CancellationToken cancellationToken)
    {
        await job.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (segment > 0)
            {
                job.LastSegment = segment;
            }

            var run = job.Run;
            if (run is not null && run.OnHardware == job.OnHardware)
            {
                var latest = run.Latest(track);
                if (segment == Header || File.Exists(run.PathOf(track, segment))
                    || (segment >= run.First && segment > latest && (run.Work.IsCompleted || segment <= Math.Max(latest, run.First) + WaitAhead)))
                {
                    return run;
                }
            }

            if (job.Failed)
            {
                return null;
            }

            await EndAsync(job).ConfigureAwait(false);
            return job.Run = await StartAsync(job, Math.Max(segment, 0), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            job.Gate.Release();
        }
    }

    /// <summary>Starts ffmpeg at a segment.</summary>
    private async Task<Run> StartAsync(Job job, int first, CancellationToken cancellationToken)
    {
        var run = new Run(Path.Combine(job.Folder, "run" + Text(++job.Runs)), first, job.Plan.Tracks.Count, job.OnHardware);

        // The pace keeps at most a third of a film waiting for its viewer.
        var room = await DiskSpaceService.ReserveForFileAsync(Path.Combine(run.Folder, "0"), job.Source.Size / 3, _configManager.Configuration.MinimumFreeDiskSpaceGb, cancellationToken).ConfigureAwait(false);
        if (room is null)
        {
            _logger.LogWarning("Could not convert {File} for a stream, since there is no room for it", FormatUtilities.SanitizeForLog(Path.GetFileName(job.Source.Path)));
            job.Failed = true;
            run.Work = Task.CompletedTask;
            return run;
        }

        for (var track = 0; track < job.Plan.Tracks.Count; track++)
        {
            Directory.CreateDirectory(Path.Combine(run.Folder, Text(track)));
        }

        _logger.LogDebug("Converting {File} for a stream from segment {First}", FormatUtilities.SanitizeForLog(Path.GetFileName(job.Source.Path)), first);
        run.Work = WorkAsync(job, run, room);
        return run;
    }

    /// <summary>Runs ffmpeg until it ends or is stopped. It never throws, since a viewer sees only whether a segment comes.</summary>
    private async Task WorkAsync(Job job, Run run, IDisposable room)
    {
        using (room)
        {
            try
            {
                await _runner.RunAsync(CommandLine(job.Source.Path, run.Folder, job.Plan, run.First, run.OnHardware), run.Stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (run.Stop.IsCancellationRequested)
            {
                _logger.LogDebug("Stopped converting {File} for a stream", FormatUtilities.SanitizeForLog(Path.GetFileName(job.Source.Path)));
            }
            // Hardware can lack the codec or be busy, and software makes the same picture.
            catch (IOException ex) when (run.OnHardware && job.LeavesHardware())
            {
                _logger.LogDebug(ex, "Converting {File} for a stream again in software", FormatUtilities.SanitizeForLog(Path.GetFileName(job.Source.Path)));
            }
            // Every other failure is the file's own, and the next play gets the original.
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not convert {File} for a stream", FormatUtilities.SanitizeForLog(Path.GetFileName(job.Source.Path)));
                job.Failed = true;
            }
        }
    }

    /// <summary>Stops a stream's ffmpeg, after whoever is starting one.</summary>
    private async Task StopAsync(Job job)
    {
        await job.Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await EndAsync(job).ConfigureAwait(false);
        }
        finally
        {
            job.Gate.Release();
        }
    }

    /// <summary>Stops a stream's ffmpeg and deletes its segments. Called inside the gate.</summary>
    private async Task EndAsync(Job job)
    {
        if (job.Run is not { } run)
        {
            return;
        }

        job.Run = null;
        await run.Stop.CancelAsync().ConfigureAwait(false);
        await run.Work.ConfigureAwait(false);
        run.Stop.Dispose();
        Delete(run.Folder);
    }

    /// <summary>Copies a header or first segment to where it outlives the run that made it, and opens it.</summary>
    private FileStream? Keep(Job job, Run run, int track, int segment)
    {
        var made = run.PathOf(track, segment);
        try
        {
            var kept = job.KeptPath(track, segment);
            Directory.CreateDirectory(Path.GetDirectoryName(kept)!);
            File.Copy(made, kept, overwrite: true);
            return OpenFile(kept);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Could not keep the start of a converted stream");
            return OpenFile(made);
        }
    }

    /// <summary>Opens a file that may be deleted while it is read, or gives null when it is gone.</summary>
    private static FileStream? OpenFile(string path)
    {
        try
        {
            return File.Exists(path) ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Deletes a folder this service made.</summary>
    private void Delete(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Could not delete the converted segments in {Path}", FormatUtilities.SanitizeForLog(folder));
        }
    }

    /// <summary>One video converted for one viewer.</summary>
    private sealed class Job(string id, string peerId, string viewerId, ConversionSource source, StreamPlan plan, string folder)
    {
        private readonly Lock _encoder = new();

        private bool _settled;

        public string Id { get; } = id;

        public string PeerId { get; } = peerId;

        public string ViewerId { get; } = viewerId;

        public ConversionSource Source { get; } = source;

        public StreamPlan Plan { get; } = plan;

        public string Folder { get; } = folder;

        public int Segments { get; } = (int)Math.Ceiling(source.RunTime.TotalSeconds / SegmentSeconds);

        /// <summary>Gets what one request at a time starts or stops ffmpeg under.</summary>
        public SemaphoreSlim Gate { get; } = new(1, 1);

        public DateTimeOffset LastAsked { get; set; }

        public int LastSegment { get; set; }

        public int Runs { get; set; }

        public Run? Run { get; set; }

        public bool Failed { get; set; }

        /// <summary>Gets a value indicating whether the picture is converted on video hardware.</summary>
        public bool OnHardware { get; private set; } = plan.Hardware is not null;

        /// <summary>
        /// Says whether a run's picture may go to a viewer, and settles the encoder when it does. A player keeps the
        /// header of the first picture it gets, which no other encoder's pictures fit.
        /// </summary>
        /// <param name="run">The run that made the picture.</param>
        /// <returns>Whether it may be sent.</returns>
        public bool Sends(Run run)
        {
            lock (_encoder)
            {
                _settled |= run.OnHardware == OnHardware;
                return run.OnHardware == OnHardware;
            }
        }

        /// <summary>Moves the picture to software, unless a viewer has part of it already.</summary>
        /// <returns>Whether it moved.</returns>
        public bool LeavesHardware()
        {
            lock (_encoder)
            {
                OnHardware = _settled && OnHardware;
                return !_settled;
            }
        }

        public string KeptPath(int track, int segment) => Path.Combine(Folder, "start", Text(track), segment == Header ? "init.mp4" : "0.m4s");
    }

    /// <summary>One run of ffmpeg, from one segment on.</summary>
    private sealed class Run(string folder, int first, int tracks, bool onHardware)
    {
        public string Folder { get; } = folder;

        public int First { get; } = first;

        public bool OnHardware { get; } = onHardware;

        public CancellationTokenSource Stop { get; } = new();

        public Task Work { get; set; } = Task.CompletedTask;

        public string PathOf(int track, int segment) => Path.Combine(Folder, Text(track), segment == Header ? "init.mp4" : Text(segment) + ".m4s");

        /// <summary>Gets the last segment of a track that is made, or -1 for none.</summary>
        public int Latest(int track) => Made(track).DefaultIfEmpty(-1).Max();

        /// <summary>Deletes the segments before one.</summary>
        public void Prune(int before, ILogger logger)
        {
            for (var track = 0; track < tracks; track++)
            {
                foreach (var segment in Made(track).Where(s => s < before).ToList())
                {
                    try
                    {
                        File.Delete(PathOf(track, segment));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        logger.LogDebug(ex, "Could not delete a converted segment that is still read");
                    }
                }
            }
        }

        private IEnumerable<int> Made(int track)
        {
            var folder = Path.Combine(Folder, Text(track));
            return Directory.Exists(folder)
                ? Directory.EnumerateFiles(folder, "*.m4s").Select(f => int.TryParse(Path.GetFileNameWithoutExtension(f), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : -1).Where(n => n >= 0)
                : Enumerable.Empty<int>();
        }
    }
}
