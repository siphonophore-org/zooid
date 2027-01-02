using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Utilities;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.Conversion;

/// <summary>Converts files with the ffmpeg Jellyfin plays with, at a low priority so playback comes first.</summary>
[PluginService(ServiceLifetime.Singleton, ServiceType = typeof(IConversionRunner))]
public sealed class FfmpegRunner : IConversionRunner
{
    /// <summary>How many lines of ffmpeg's errors are kept for the log.</summary>
    private const int ErrorLines = 8;

    private readonly IMediaEncoder _encoder;
    private readonly IServerConfigurationManager _serverConfig;
    private readonly ILogger<FfmpegRunner> _logger;

    /// <summary>Initializes a new instance of the <see cref="FfmpegRunner"/> class.</summary>
    /// <param name="encoder">Knows where ffmpeg is and reads files with ffprobe.</param>
    /// <param name="serverConfig">Holds Jellyfin's playback settings, which name the video hardware.</param>
    /// <param name="logger">Writes what ffmpeg could not do.</param>
    public FfmpegRunner(IMediaEncoder encoder, IServerConfigurationManager serverConfig, ILogger<FfmpegRunner> logger)
    {
        ArgumentNullException.ThrowIfNull(encoder);
        ArgumentNullException.ThrowIfNull(serverConfig);
        ArgumentNullException.ThrowIfNull(logger);
        _encoder = encoder;
        _serverConfig = serverConfig;
        _logger = logger;
    }

    /// <inheritdoc />
    public HardwareVideo? Hardware => HardwareVideo.From(_serverConfig.GetEncodingOptions(), _encoder.SupportsEncoder, OperatingSystem.IsWindows());

    /// <inheritdoc />
    public async Task<ConversionSource> ProbeAsync(Guid itemId, string path, bool isAudio, CancellationToken cancellationToken)
    {
        var info = await _encoder.GetMediaInfo(
            new MediaInfoRequest
            {
                MediaType = isAudio ? DlnaProfileType.Audio : DlnaProfileType.Video,
                MediaSource = new MediaSourceInfo { Path = path, Protocol = MediaProtocol.File }
            },
            cancellationToken).ConfigureAwait(false);
        return new ConversionSource(itemId, path, isAudio, info.MediaStreams.ToList(), new FileInfo(path).Length, TimeSpan.FromTicks(info.RunTimeTicks ?? 0));
    }

    /// <summary>Builds the whole command line around a plan's arguments.</summary>
    /// <param name="input">The file to read.</param>
    /// <param name="output">The file to write.</param>
    /// <param name="before">The plan's arguments before the input.</param>
    /// <param name="arguments">The plan's arguments.</param>
    /// <returns>Every argument, in order.</returns>
    public static IReadOnlyList<string> CommandLine(string input, string output, IReadOnlyList<string> before, IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(arguments);
        var all = new List<string>();
        all.Put("-nostdin", "-y", "-hide_banner", "-loglevel", "error", "-progress", "pipe:1");
        all.AddRange(before);
        all.Put("-fflags", "+genpts", "-i", "file:" + input);
        all.AddRange(arguments);
        all.Put("-max_muxing_queue_size", "4096", "file:" + output);
        return all;
    }

    /// <summary>Reads how much is written from one line of ffmpeg's progress.</summary>
    /// <param name="line">The line.</param>
    /// <returns>The run time written, or null for any other line.</returns>
    public static TimeSpan? ProgressOf(string? line)
        => line?.StartsWith("out_time_us=", StringComparison.Ordinal) == true
            && long.TryParse(line.AsSpan(12), NumberStyles.None, CultureInfo.InvariantCulture, out var us)
                ? TimeSpan.FromMicroseconds(us)
                : null;

    /// <inheritdoc />
    public Task ConvertAsync(string input, string output, IReadOnlyList<string> before, IReadOnlyList<string> arguments, IProgress<TimeSpan>? progress, CancellationToken cancellationToken)
        => RunAsync(CommandLine(input, output, before, arguments), true, progress, cancellationToken);

    /// <inheritdoc />
    public Task RunAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        return RunAsync(arguments, false, null, cancellationToken);
    }

    /// <summary>Runs ffmpeg until it ends, and stops it when the token is cancelled.</summary>
    private async Task RunAsync(IReadOnlyList<string> arguments, bool lowPriority, IProgress<TimeSpan>? progress, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(_encoder.EncoderPath) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        _logger.LogDebug("Converting with {Path} {Arguments}", start.FileName, FormatUtilities.SanitizeForLog(string.Join(' ', start.ArgumentList)));
        using var process = new Process { StartInfo = start };
        process.Start();
        try
        {
            if (lowPriority)
            {
                process.PriorityClass = ProcessPriorityClass.BelowNormal;
            }
        }
        // A system that does not let the priority change converts at the normal one.
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
        {
            _logger.LogDebug(ex, "Could not lower the priority of a conversion");
        }

        var errors = new Queue<string>();
        try
        {
            var reading = ReadErrorsAsync(process.StandardError, errors, cancellationToken);
            while (await process.StandardOutput.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
            {
                if (ProgressOf(line) is { } written)
                {
                    progress?.Report(written);
                }
            }

            await reading.ConfigureAwait(false);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }

        if (process.ExitCode != 0)
        {
            _logger.LogWarning("ffmpeg could not convert {Path}: {Errors}", FormatUtilities.SanitizeForLog(InputOf(arguments)), FormatUtilities.SanitizeForLog(string.Join(" | ", errors)));
            throw new ReasonIOException(TranslationKeys.ConversionFfmpegFailed);
        }
    }

    /// <summary>Gets the file a command line reads, for the log.</summary>
    private static string InputOf(IReadOnlyList<string> arguments) => arguments.SkipWhile(a => a != "-i").Skip(1).FirstOrDefault() ?? string.Empty;

    /// <summary>Keeps the last lines ffmpeg writes about what went wrong.</summary>
    private static async Task ReadErrorsAsync(StreamReader reader, Queue<string> errors, CancellationToken cancellationToken)
    {
        while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            errors.Enqueue(line);
            if (errors.Count > ErrorLines)
            {
                errors.Dequeue();
            }
        }
    }
}
