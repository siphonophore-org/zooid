namespace Jellyfin.Plugin.Zooid.Models.ContentSync;

/// <summary>
/// What a version's picture and sound are, as probed on this server.
/// </summary>
/// <param name="Height">The video height in pixels, such as 2160.</param>
/// <param name="Hdr">The dynamic range.</param>
/// <param name="VideoBitrate">The video bitrate in bits per second, 0 when unknown.</param>
/// <param name="AudioChannels">The most channels any audio track has.</param>
/// <param name="LosslessAudio">Whether the best audio track is lossless.</param>
public sealed record MediaQuality(int Height, HdrKind Hdr, long VideoBitrate, int AudioChannels, bool LosslessAudio)
{
    /// <summary>Gets a quality for a version nothing is known about.</summary>
    public static MediaQuality Unknown { get; } = new(0, HdrKind.Sdr, 0, 0, false);
}
