using System.Linq;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.Links;
using Jellyfin.Plugin.Zooid.Services.Links;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Links;

/// <summary>
/// The stand-in order must balance a server's rating of this one, this one's rank of it, and free slots.
/// </summary>
public class StandInScoreTests
{
    private static StandInCandidate C(string id, ReaderRating rating = ReaderRating.Medium, int rank = 0, bool own = false, long room = 10, int open = 0, long speed = 0) =>
        new(id, rating, rank, own, room, open, speed);

    /// <summary>
    /// A source that rates this server Low loses to a depot that rates it Medium.
    /// True: a source can hand its load to depots.
    /// False: ratings would change nothing.
    /// </summary>
    [Fact]
    public void Order_LowSourceLosesToMediumDepot()
    {
        var order = StandInScore.Order(new[] { C("source", ReaderRating.Low, rank: 0, own: true), C("depot", ReaderRating.Medium, rank: 2) });

        Assert.Equal("depot", order[0].ServerId);
    }

    /// <summary>
    /// None comes last whatever its score, and is still tried.
    /// True: None means last resort, not never.
    /// False: a None server would win or be dropped.
    /// </summary>
    [Fact]
    public void Order_NoneIsLastResort()
    {
        var order = StandInScore.Order(new[] { C("none", ReaderRating.None, rank: 0, own: true), C("low", ReaderRating.Low, rank: 5, open: 3) });

        Assert.Equal(new[] { "low", "none" }, order.Select(c => c.ServerId));
    }

    /// <summary>
    /// A full server is left out.
    /// True: a play never goes to a server with no slot.
    /// False: plays would be refused at a full server.
    /// </summary>
    [Fact]
    public void Order_FullLeftOut()
    {
        var order = StandInScore.Order(new[] { C("full", room: 0), C("free") });

        Assert.Equal(new[] { "free" }, order.Select(c => c.ServerId));
    }

    /// <summary>
    /// An idle server beats a busy one of the same rating and rank, and ties go to the link's own server.
    /// True: load spreads, and equal choices stay on today's server.
    /// False: plays would pile onto one server.
    /// </summary>
    [Fact]
    public void Order_IdleThenOwnServer()
    {
        Assert.Equal("idle", StandInScore.Order(new[] { C("busy", open: 2), C("idle") })[0].ServerId);
        Assert.Equal("own", StandInScore.Order(new[] { C("other", rank: 1), C("own", rank: 1, own: true) })[0].ServerId);
    }

    /// <summary>
    /// The scores add up as documented.
    /// True: the page's explanation matches the code.
    /// False: the docs would mislead.
    /// </summary>
    [Fact]
    public void Score_Adds()
    {
        Assert.Equal(9 + 3 + 2, StandInScore.Score(C("x", ReaderRating.High, 0)));
        Assert.Equal(3 + 1 + 1, StandInScore.Score(C("x", ReaderRating.Low, 7, open: 1)));
    }
}
