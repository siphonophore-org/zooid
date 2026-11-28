using System;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Services.Links;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Links;

/// <summary>
/// A viewer ID must name one user to one connection, the same every time, and never carry the user's own ID.
/// </summary>
public sealed class LinkViewerTests
{
    private static readonly Guid User = Guid.Parse("0123456789abcdef0123456789abcdef");

    private static SourceServer Connection(string id) => new() { Identity = new ConnectionIdentity { ServerId = id, Accepted = true } };

    /// <summary>
    /// The same user on the same connection always gets the same ID, of a fixed length, without the user's ID in it.
    /// True: the source counts one viewer's streams together and learns nothing about who they are.
    /// False: each request would be a new viewer, or the source could read the user's ID.
    /// </summary>
    [Fact]
    public void IdFor_SameUserAndConnection_IsStableAndOpaque()
    {
        var first = LinkViewer.IdFor(Connection("server-a"), User);

        var second = LinkViewer.IdFor(Connection("server-a"), User);

        Assert.Equal(first, second);
        Assert.Equal(LinkViewer.Length, first!.Length);
        Assert.DoesNotContain(User.ToString("N"), first, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// One user gets a different ID on each connection, and two users differ on one connection.
    /// True: two sources cannot match up a viewer between them.
    /// False: sources comparing notes could follow one person across servers.
    /// </summary>
    [Fact]
    public void IdFor_OtherConnectionOrUser_Differs()
    {
        var here = LinkViewer.IdFor(Connection("server-a"), User);

        Assert.NotEqual(here, LinkViewer.IdFor(Connection("server-b"), User));
        Assert.NotEqual(here, LinkViewer.IdFor(Connection("server-a"), Guid.NewGuid()));
    }

    /// <summary>
    /// The probe, with no user or the empty ID, has no viewer, and a missing connection is refused.
    /// True: the probe is never counted as a viewer.
    /// False: every probe would be counted as one viewer's stream.
    /// </summary>
    [Fact]
    public void IdFor_NoUser_HasNoViewer()
    {
        Assert.Null(LinkViewer.IdFor(Connection("server-a"), null));
        Assert.Null(LinkViewer.IdFor(Connection("server-a"), Guid.Empty));
        Assert.Throws<ArgumentNullException>(() => LinkViewer.IdFor(null!, User));
    }
}
