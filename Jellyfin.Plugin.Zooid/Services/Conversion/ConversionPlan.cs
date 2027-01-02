using System.Collections.Generic;

namespace Jellyfin.Plugin.Zooid.Services.Conversion;

/// <summary>How one file is converted.</summary>
/// <param name="Extension">The converted file's extension, with its dot.</param>
/// <param name="Arguments">The ffmpeg arguments between the input and the output.</param>
/// <param name="Fallback">The arguments to try when ffmpeg refuses the first ones, or null when there are none.</param>
/// <param name="EstimatedBytes">The most room the converted file is expected to need.</param>
public sealed record ConversionPlan(string Extension, IReadOnlyList<string> Arguments, IReadOnlyList<string>? Fallback, long EstimatedBytes)
{
    /// <summary>Gets the conversion on video hardware, or null when this server has none that can do it.</summary>
    public HardwareAttempt? Hardware { get; init; }
}
