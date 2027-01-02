using System;
using System.Linq;
using System.Xml.Linq;
using Jellyfin.Plugin.Zooid.Services.Links;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Links;

/// <summary>The list ffmpeg reads a converted stream by.</summary>
public sealed class DashManifestTests
{
    /// <summary>
    /// A stream with a picture and two sound tracks is listed.
    /// True: each track is on its own, in order, with the run time and the secret in every address.
    /// False: ffmpeg would mix the tracks up, stop early, or be refused.
    /// </summary>
    [Fact]
    public void Write_ListsEachTrackAlone()
    {
        var root = XDocument.Parse(DashManifest.Write(new ConvertedLink().Stream, "s&k")).Root!;

        Assert.Equal("PT5400S", root.Attribute("mediaPresentationDuration")!.Value);
        Assert.Equal(new[] { "video/mp4", "audio/mp4", "audio/mp4" }, root.Descendants().Where(e => e.Name.LocalName == "Representation").Select(e => e.Attribute("mimeType")!.Value));
        var templates = root.Descendants().Where(e => e.Name.LocalName == "SegmentTemplate").ToList();
        Assert.Equal(new[] { "0/$Number$?k=s&k", "1/$Number$?k=s&k", "2/$Number$?k=s&k" }, templates.Select(t => t.Attribute("media")!.Value));
        Assert.Equal("0/-1?k=s&k", templates[0].Attribute("initialization")!.Value);
        Assert.All(templates, t => Assert.Equal("3", t.Attribute("duration")!.Value));
    }
}
