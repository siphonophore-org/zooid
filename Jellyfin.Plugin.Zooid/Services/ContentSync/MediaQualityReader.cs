using System;
using System.Linq;
using Jellyfin.Plugin.Zooid.Models.ContentSync;
using Jellyfin.Sdk.Generated.Models;

namespace Jellyfin.Plugin.Zooid.Services.ContentSync;

/// <summary>
/// Reads a version's picture and sound from the media info a connection sends with an item.
/// </summary>
public static class MediaQualityReader
{
    private static readonly string[] LosslessCodecs = { "flac", "truehd", "alac", "pcm", "mlp" };

    /// <summary>
    /// Reads an item's quality from its first media source.
    /// </summary>
    /// <param name="item">The item, with its media sources.</param>
    /// <returns>The quality, or <see cref="MediaQuality.Unknown"/> when it has no media info.</returns>
    public static MediaQuality Read(BaseItemDto item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var streams = item.MediaSources?.FirstOrDefault()?.MediaStreams;
        if (streams is null || streams.Count == 0)
        {
            return MediaQuality.Unknown;
        }

        var video = streams.FirstOrDefault(s => s.Type == MediaStream_Type.Video);
        var audio = streams.Where(s => s.Type == MediaStream_Type.Audio).ToList();
        var best = audio.OrderByDescending(a => a.Channels ?? 0).ThenByDescending(Lossless).FirstOrDefault();
        return new MediaQuality(
            video?.Height ?? 0,
            HdrOf(video?.VideoRangeType),
            video?.BitRate ?? 0,
            best?.Channels ?? 0,
            best is not null && Lossless(best));
    }

    private static bool Lossless(MediaStream audio)
    {
        var codec = audio.Codec?.ToLowerInvariant() ?? string.Empty;
        return LosslessCodecs.Any(c => codec.StartsWith(c, StringComparison.Ordinal))
            || (codec == "dts" && audio.Profile?.Contains("MA", StringComparison.OrdinalIgnoreCase) == true);
    }

    private static HdrKind HdrOf(MediaStream_VideoRangeType? range) => range switch
    {
        MediaStream_VideoRangeType.DOVI or MediaStream_VideoRangeType.DOVIWithHDR10 or MediaStream_VideoRangeType.DOVIWithHLG or MediaStream_VideoRangeType.DOVIWithSDR => HdrKind.DolbyVision,
        MediaStream_VideoRangeType.HDR10 or MediaStream_VideoRangeType.HDR10Plus => HdrKind.Hdr10,
        MediaStream_VideoRangeType.HLG => HdrKind.Hlg,
        _ => HdrKind.Sdr,
    };
}
