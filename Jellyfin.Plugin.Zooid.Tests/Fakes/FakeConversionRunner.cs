using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Services.Conversion;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.Zooid.Tests.Fakes;

/// <summary>Stands in for ffmpeg. It reads every file as a 90 minute video and writes a four byte one.</summary>
public sealed class FakeConversionRunner : IConversionRunner
{
    /// <summary>Gets or sets the codec every file is read with.</summary>
    public string Codec { get; set; } = "vc1";

    /// <summary>Gets or sets the running time of what it writes.</summary>
    public TimeSpan MadeLength { get; set; } = TimeSpan.FromMinutes(90);

    /// <summary>Gets what the next conversions throw, in order, with null for one that works.</summary>
    public Queue<Exception?> Outcomes { get; } = new();

    /// <summary>Gets the names of the files converted, in order.</summary>
    public List<string> Converted { get; } = new();

    /// <summary>Gets or sets what a conversion waits for, or null to finish at once.</summary>
    public TaskCompletionSource? Hold { get; set; }

    /// <summary>Gets or sets what happens while a file is converted.</summary>
    public Action? During { get; set; }

    /// <inheritdoc/>
    public HardwareVideo? Hardware { get; set; }

    /// <summary>Gets the arguments before the input of each conversion, in order.</summary>
    public List<IReadOnlyList<string>> Before { get; } = new();

    /// <inheritdoc/>
    public Task<ConversionSource> ProbeAsync(Guid itemId, string path, bool isAudio, CancellationToken cancellationToken)
        => Task.FromResult(new ConversionSource(itemId, path, isAudio, [new MediaStream { Type = MediaStreamType.Video, Index = 0, Codec = Codec, Width = 1920, Height = 1080 }], new FileInfo(path).Length, path.Contains("converted", StringComparison.Ordinal) ? MadeLength : TimeSpan.FromMinutes(90)));

    /// <summary>Gets the command lines run for streams, in order.</summary>
    public List<IReadOnlyList<string>> Runs { get; } = new();

    /// <summary>Gets or sets what a stream's ffmpeg does, or null to run until it is stopped.</summary>
    public Func<IReadOnlyList<string>, CancellationToken, Task>? Run { get; set; }

    /// <inheritdoc/>
    public Task RunAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        Runs.Add(arguments);
        return Run?.Invoke(arguments, cancellationToken) ?? Task.Delay(Timeout.Infinite, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task ConvertAsync(string input, string output, IReadOnlyList<string> before, IReadOnlyList<string> arguments, IProgress<TimeSpan>? progress, CancellationToken cancellationToken)
    {
        Converted.Add(Path.GetFileName(input));
        Before.Add(before);
        await File.WriteAllTextAsync(output, "made", cancellationToken);
        if (Hold is not null)
        {
            await Hold.Task.WaitAsync(cancellationToken);
        }

        During?.Invoke();
        if (Outcomes.TryDequeue(out var error) && error is not null)
        {
            throw error;
        }
    }
}
