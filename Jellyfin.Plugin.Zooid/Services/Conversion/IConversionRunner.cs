using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.Zooid.Services.Conversion;

/// <summary>Reads and converts media files.</summary>
public interface IConversionRunner
{
    /// <summary>Gets the video hardware Jellyfin is set to play with, or null when it encodes in software.</summary>
    HardwareVideo? Hardware { get; }

    /// <summary>Reads what a file holds from the file itself.</summary>
    /// <param name="itemId">The item the file belongs to.</param>
    /// <param name="path">The file.</param>
    /// <param name="isAudio">Whether the file is music or an audiobook.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The streams, size, and run time.</returns>
    Task<ConversionSource> ProbeAsync(Guid itemId, string path, bool isAudio, CancellationToken cancellationToken);

    /// <summary>Converts a file into a new one.</summary>
    /// <param name="input">The file to read.</param>
    /// <param name="output">The file to write.</param>
    /// <param name="before">The arguments before the input, which open video hardware.</param>
    /// <param name="arguments">The arguments between the two.</param>
    /// <param name="progress">Told how much of the run time is written.</param>
    /// <param name="cancellationToken">Stops the conversion.</param>
    /// <returns>A task that ends when the file is written, and throws when it could not be.</returns>
    Task ConvertAsync(string input, string output, IReadOnlyList<string> before, IReadOnlyList<string> arguments, IProgress<TimeSpan>? progress, CancellationToken cancellationToken);

    /// <summary>Runs ffmpeg for a stream someone is watching, at the priority playback has.</summary>
    /// <param name="arguments">Every argument, in order.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>A task that ends when ffmpeg does, and throws when it failed.</returns>
    Task RunAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken);
}
