using System.Collections.Generic;

namespace Jellyfin.Plugin.Zooid.Services.Conversion;

/// <summary>A conversion on this server's video hardware, tried before the one in software.</summary>
/// <param name="Input">The ffmpeg arguments before the input, which open the hardware.</param>
/// <param name="Arguments">The arguments that replace the software ones.</param>
public sealed record HardwareAttempt(IReadOnlyList<string> Input, IReadOnlyList<string> Arguments);
