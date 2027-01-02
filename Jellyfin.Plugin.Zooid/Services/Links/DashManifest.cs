using System;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Xml;
using Jellyfin.Plugin.Zooid.Models.Conversion;
using Jellyfin.Plugin.Zooid.Services.Conversion;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.Zooid.Services.Links;

/// <summary>
/// Writes the list of a converted stream's tracks and segments that ffmpeg reads it by. It is DASH, since ffmpeg starts
/// a DASH stream at the segment it jumps to, and skips to the next keyframe in an HLS one.
/// </summary>
public static class DashManifest
{
    /// <summary>The kind of document this is.</summary>
    public const string ContentType = "application/dash+xml";

    /// <summary>Writes the list.</summary>
    /// <param name="stream">The converted stream.</param>
    /// <param name="key">The link's secret, which every address carries.</param>
    /// <returns>The document.</returns>
    public static string Write(ConvertedStreamAnswer stream, string key)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(key);
        var text = new StringBuilder();
        using (var xml = XmlWriter.Create(text, new XmlWriterSettings { OmitXmlDeclaration = true }))
        {
            xml.WriteStartElement("MPD", "urn:mpeg:dash:schema:mpd:2011");
            xml.WriteAttributeString("profiles", "urn:mpeg:dash:profile:isoff-live:2011");
            xml.WriteAttributeString("type", "static");
            xml.WriteAttributeString("mediaPresentationDuration", "PT" + TimeSpan.FromTicks(stream.RunTimeTicks).TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture) + "S");
            xml.WriteAttributeString("minBufferTime", "PT" + ConvertedStreams.SegmentSeconds + "S");
            xml.WriteStartElement("Period");
            xml.WriteAttributeString("start", "PT0S");
            foreach (var (track, number) in stream.Streams.Select((s, i) => (s, i.ToString(CultureInfo.InvariantCulture))))
            {
                var kind = track.Type == MediaStreamType.Video ? "video" : "audio";
                xml.WriteStartElement("AdaptationSet");
                xml.WriteAttributeString("contentType", kind);
                xml.WriteAttributeString("segmentAlignment", "true");
                xml.WriteStartElement("Representation");
                xml.WriteAttributeString("id", number);
                xml.WriteAttributeString("mimeType", kind + "/mp4");
                xml.WriteAttributeString("bandwidth", Math.Max(1, track.BitRate ?? 1).ToString(CultureInfo.InvariantCulture));
                xml.WriteStartElement("SegmentTemplate");
                xml.WriteAttributeString("timescale", "1");
                xml.WriteAttributeString("duration", ConvertedStreams.SegmentSeconds.ToString(CultureInfo.InvariantCulture));
                xml.WriteAttributeString("startNumber", "0");
                xml.WriteAttributeString("initialization", number + "/" + ConvertedStreams.Header.ToString(CultureInfo.InvariantCulture) + "?k=" + key);
                xml.WriteAttributeString("media", number + "/$Number$?k=" + key);
                xml.WriteEndElement();
                xml.WriteEndElement();
                xml.WriteEndElement();
            }

            xml.WriteEndElement();
            xml.WriteEndElement();
        }

        return text.ToString();
    }
}
