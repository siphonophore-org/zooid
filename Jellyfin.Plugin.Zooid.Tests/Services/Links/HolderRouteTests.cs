using Jellyfin.Plugin.Zooid.Services.Links;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Links;

/// <summary>
/// A holder route is a link route to the holder's entry that also names the File ID it holds, and never equals a plain route.
/// </summary>
public class HolderRouteTests
{
    /// <summary>
    /// A holder route counts against its holder's entry like any route, and is told apart from a stream from that server.
    /// True: this server's stream limits for the holder hold, and a holder is never streamed from as if it had the item.
    /// False: a holder's reads would go uncounted, or be sent to the holder's link stream route.
    /// </summary>
    [Fact]
    public void HolderRoute_IsALinkRouteThatNamesItsFile()
    {
        LinkRoute route = new HolderRoute("d", "aaaa", "5-abc");

        Assert.Equal(("d", "aaaa"), (route.ServerKey, route.ItemId));
        Assert.NotEqual(new LinkRoute("d", "aaaa"), route);
        Assert.Equal("5-abc", Assert.IsType<HolderRoute>(route).FileId);
    }
}
