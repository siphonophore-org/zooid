using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Jellyfin.Plugin.Zooid.Models.Conversion;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.Zooid.Services.Conversion;

/// <summary>Decides how sound is converted, for the tracks of a video and for a music file.</summary>
public static class AudioPlanner
{
    private static readonly HashSet<string> LosslessCodecs = new(StringComparer.OrdinalIgnoreCase)
    {
        "flac", "alac", "ape", "wavpack", "tta", "tak", "mlp", "truehd", "wmalossless"
    };

    /// <summary>The bitrate a lossy track is counted at when its own is not known.</summary>
    private const long UnknownTrackBitrate = 640_000;

    /// <summary>Says whether a track holds every bit of its master.</summary>
    /// <param name="stream">The track.</param>
    /// <returns><c>true</c> for a lossless track.</returns>
    public static bool IsLossless(MediaStream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var codec = stream.Codec ?? string.Empty;
        return LosslessCodecs.Contains(codec)
            || codec.StartsWith("pcm", StringComparison.OrdinalIgnoreCase)
            || (Is(codec, "dts", "dca") && stream.Profile?.Contains("MA", StringComparison.OrdinalIgnoreCase) == true);
    }

    /// <summary>Decides what happens to one track of a video.</summary>
    /// <param name="stream">The track in the source.</param>
    /// <param name="wish">The format asked for.</param>
    /// <returns>The encoder, channels, and bits a second, with no encoder for a track that is kept.</returns>
    public static (string? Encoder, int Channels, long Bitrate) ForTrack(MediaStream stream, ConversionWish wish)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(wish);
        var codec = stream.Codec ?? string.Empty;
        var held = stream.Channels ?? 0;
        var fits = wish.MaxChannels <= 0 || held <= wish.MaxChannels;
        var lossless = IsLossless(stream);
        var keeps = wish.AudioCodec switch
        {
            ConversionAudioCodec.Ac3 => Is(codec, "ac3"),
            ConversionAudioCodec.Eac3 => Is(codec, "eac3", "ac3"),
            ConversionAudioCodec.Opus => Is(codec, "opus"),
            ConversionAudioCodec.Flac => Is(codec, "flac") || (!lossless && (wish.Container == ConversionContainer.Mkv || Is(codec, "aac", "mp3", "ac3", "eac3", "opus"))),
            _ => Is(codec, "aac", "mp3")
        };
        if (keeps && fits)
        {
            return (null, held, stream.BitRate ?? (lossless ? 0 : UnknownTrackBitrate));
        }

        var encoder = wish.AudioCodec switch
        {
            ConversionAudioCodec.Ac3 => "ac3",
            ConversionAudioCodec.Eac3 => "eac3",
            ConversionAudioCodec.Opus => "libopus",
            ConversionAudioCodec.Flac when lossless => "flac",
            _ => "aac"
        };
        var most = encoder is "ac3" or "eac3" ? 6 : 8;
        if (wish.MaxChannels > 0)
        {
            most = Math.Min(most, wish.MaxChannels);
        }

        var channels = held <= 0 ? 0 : Math.Min(held, most);
        return (encoder, channels, BitrateOf(encoder, channels <= 0 ? Math.Min(6, most) : channels));
    }

    /// <summary>Plans a music file or audiobook.</summary>
    /// <param name="source">The file.</param>
    /// <param name="wish">The format asked for.</param>
    /// <returns>The plan, or null when the file is taken as it is.</returns>
    public static ConversionPlan? ForMusic(ConversionSource source, ConversionWish wish)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(wish);
        var track = source.Streams.FirstOrDefault(s => s.Type == MediaStreamType.Audio && !s.IsExternal);
        if (track is null || wish.MusicFormat == ConversionMusicFormat.Original)
        {
            return null;
        }

        var codec = track.Codec ?? string.Empty;
        var extension = System.IO.Path.GetExtension(source.Path);
        var limit = wish.MusicBitrateKbps * 1000L;
        var lossless = IsLossless(track);
        string encoder;
        string target;
        if (wish.MusicFormat == ConversionMusicFormat.Flac)
        {
            if (!lossless || Is(codec, "flac"))
            {
                return null;
            }

            (encoder, target) = ("flac", ".flac");
        }
        else
        {
            // Changing one lossy format into another only loses sound, so a file nearly everything plays is kept when it is small enough.
            var plays = Is(codec, "aac", "mp3") || (wish.MusicFormat == ConversionMusicFormat.Opus && Is(codec, "opus"));
            if (plays && (track.BitRate is not > 0 || track.BitRate <= limit * 11 / 10))
            {
                return null;
            }

            (encoder, target) = wish.MusicFormat switch
            {
                ConversionMusicFormat.Mp3 => ("libmp3lame", ".mp3"),
                ConversionMusicFormat.Opus => ("libopus", ".opus"),
                _ => ("aac", ".m4a")
            };

            // An audiobook in an M4B keeps its chapters and its kind only as an M4B.
            if (Is(extension, ".m4b"))
            {
                (encoder, target) = ("aac", ".m4b");
            }
        }

        var arguments = new List<string> { "-map", "0:" + Text(track.Index) };
        var covers = target == ".opus"
            ? new List<MediaStream>()
            : source.Streams.Where(s => s.Type == MediaStreamType.EmbeddedImage && !s.IsExternal && Is(s.Codec ?? string.Empty, "mjpeg", "png")).Take(1).ToList();
        foreach (var cover in covers)
        {
            arguments.Put("-map", "0:" + Text(cover.Index), "-c:v", "copy", "-disposition:v", "attached_pic");
        }

        // Ogg keeps its tags on the track and not on the file.
        arguments.Put("-map_metadata", Is(extension, ".ogg", ".oga", ".opus") ? "0:s:a:0" : "0", "-map_chapters", "0", "-c:a", encoder);

        var held = track.Channels ?? 0;
        var channels = encoder == "libmp3lame" ? Math.Min(held, 2) : Math.Min(held, 8);
        if (LayoutOf(encoder, channels) is { } layout)
        {
            arguments.Put("-filter:a", "aformat=channel_layouts=" + layout);
        }

        if (encoder != "flac")
        {
            var bitrate = channels > 2 ? limit * channels / 2 : limit;
            if (!lossless && track.BitRate is > 0)
            {
                bitrate = Math.Min(bitrate, track.BitRate.Value);
            }

            arguments.Put("-b:a", Text(encoder == "libmp3lame" ? Math.Min(bitrate, 320_000) : bitrate));
        }

        if (target is ".m4a" or ".m4b")
        {
            arguments.Put("-movflags", "+faststart", "-f", "ipod");
        }
        else if (target == ".mp3")
        {
            arguments.Put("-id3v2_version", "3");
        }

        return new ConversionPlan(target, arguments, null, source.Size);
    }

    /// <summary>Gets the channel layout an encoder is given, since each encoder takes only some.</summary>
    /// <param name="encoder">The encoder.</param>
    /// <param name="channels">How many channels the track gets, or 0 when that is not known.</param>
    /// <returns>The layouts to choose from, or null to leave the track's own.</returns>
    public static string? LayoutOf(string encoder, int channels) => channels switch
    {
        1 => "mono",
        2 => "stereo",
        3 => encoder == "libopus" ? "3.0" : "2.1|3.0",
        4 => encoder == "libopus" ? "quad" : "quad|4.0",
        5 => "5.0",
        6 => "5.1",
        7 => "6.1",
        8 => "7.1",
        _ => null
    };

    /// <summary>Gets the bitrate a track is encoded at, by its encoder and channels.</summary>
    private static long BitrateOf(string encoder, int channels) => encoder switch
    {
        "flac" => 0,
        "ac3" or "eac3" => channels <= 2 ? 224_000 : 640_000,
        "libopus" => channels <= 2 ? 160_000 : channels <= 6 ? 384_000 : 512_000,
        _ => channels <= 2 ? 192_000 : channels * 64_000L
    };

    /// <summary>Says whether a text is one of several, in any case.</summary>
    internal static bool Is(string value, params string[] options) => options.Contains(value, StringComparer.OrdinalIgnoreCase);

    /// <summary>Adds several arguments in order.</summary>
    internal static void Put(this List<string> arguments, params string[] values) => arguments.AddRange(values);

    /// <summary>Writes a number the way ffmpeg reads it.</summary>
    internal static string Text(long value) => value.ToString(CultureInfo.InvariantCulture);
}
