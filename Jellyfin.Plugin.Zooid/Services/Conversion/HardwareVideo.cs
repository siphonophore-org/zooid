using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.Zooid.Services.Conversion;

/// <summary>The video hardware Jellyfin plays with, as its playback settings name it.</summary>
/// <param name="Type">The kind of hardware.</param>
/// <param name="Device">The device's path, or empty to let ffmpeg find it.</param>
/// <param name="IsWindows">Whether this server runs on Windows, where some hardware is reached another way.</param>
/// <param name="Encoders">The hardware encoders this ffmpeg has.</param>
/// <param name="Decodes">The codecs the hardware reads.</param>
/// <param name="DecodesTenBitHevc">Whether it reads HEVC in 10 bits.</param>
/// <param name="DecodesTenBitVp9">Whether it reads VP9 in 10 bits.</param>
public sealed record HardwareVideo(
    HardwareAccelerationType Type,
    string Device,
    bool IsWindows,
    IReadOnlyList<string> Encoders,
    IReadOnlyList<string> Decodes,
    bool DecodesTenBitHevc,
    bool DecodesTenBitVp9)
{
    /// <summary>The codecs hardware may encode, as ffmpeg names them.</summary>
    private static readonly string[] Codecs = ["h264", "hevc", "av1"];

    /// <summary>Reads the hardware from Jellyfin's playback settings.</summary>
    /// <param name="options">The settings.</param>
    /// <param name="hasEncoder">Says whether ffmpeg has an encoder.</param>
    /// <param name="isWindows">Whether this server runs on Windows.</param>
    /// <returns>The hardware, or null when Jellyfin encodes in software.</returns>
    public static HardwareVideo? From(EncodingOptions options, Func<string, bool> hasEncoder, bool isWindows)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(hasEncoder);
        if (!options.EnableHardwareEncoding || options.HardwareAccelerationType == HardwareAccelerationType.none)
        {
            return null;
        }

        var type = options.HardwareAccelerationType;
        var encoders = Codecs.Select(c => c + "_" + type).Where(hasEncoder).ToList();
        var device = type == HardwareAccelerationType.vaapi ? options.VaapiDevice : type == HardwareAccelerationType.qsv ? options.QsvDevice : null;
        return encoders.Count == 0 ? null : new HardwareVideo(
            type,
            device ?? string.Empty,
            isWindows,
            encoders,
            options.HardwareDecodingCodecs ?? [],
            options.EnableDecodingColorDepth10Hevc,
            options.EnableDecodingColorDepth10Vp9);
    }
}
