using System;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Connections;

/// <summary>
/// An introduction ticket must prove the introduced server agreed, to that one server.
/// </summary>
public class IntroductionTicketTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// A ticket checks against its issuer's key for the server it names.
    /// True: an honest introduction passes.
    /// False: no introduction could finish.
    /// </summary>
    [Fact]
    public void IssueCheck_Honest_Passes()
    {
        var b = IdentityKeys.Create(Now.UtcDateTime);

        var ticket = IntroductionTicket.Issue(b, "cccccccccccccccccccccccccccccccc", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", Now);

        Assert.True(ticket.Check(b.SigningPublicKey, "cccccccccccccccccccccccccccccccc", Now));
    }

    /// <summary>
    /// A ticket checked against another key fails.
    /// True: the introducer cannot swap in its own key.
    /// False: the introducer could pose as the introduced server.
    /// </summary>
    [Fact]
    public void Check_IntroducersKey_Fails()
    {
        var a = IdentityKeys.Create(Now.UtcDateTime);
        var b = IdentityKeys.Create(Now.UtcDateTime);
        var ticket = IntroductionTicket.Issue(b, "cccccccccccccccccccccccccccccccc", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", Now);

        Assert.False(ticket.Check(a.SigningPublicKey, "cccccccccccccccccccccccccccccccc", Now));
    }

    /// <summary>
    /// A ticket for one server does not work for another.
    /// True: an introduction to C cannot be used by D.
    /// False: a ticket could connect anyone.
    /// </summary>
    [Fact]
    public void Check_OtherServer_Fails()
    {
        var b = IdentityKeys.Create(Now.UtcDateTime);
        var ticket = IntroductionTicket.Issue(b, "cccccccccccccccccccccccccccccccc", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", Now);

        Assert.False(ticket.Check(b.SigningPublicKey, "dddddddddddddddddddddddddddddddd", Now));
    }

    /// <summary>
    /// A changed field breaks the signature, and an old ticket expires.
    /// True: tickets cannot be edited or kept forever.
    /// False: an introducer could change the target or reuse old tickets.
    /// </summary>
    [Fact]
    public void Check_ChangedOrExpired_Fails()
    {
        var b = IdentityKeys.Create(Now.UtcDateTime);
        var ticket = IntroductionTicket.Issue(b, "cccccccccccccccccccccccccccccccc", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", Now);

        Assert.False((ticket with { IntroducerId = "eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee" }).Check(b.SigningPublicKey, "cccccccccccccccccccccccccccccccc", Now));
        Assert.False(ticket.Check(b.SigningPublicKey, "cccccccccccccccccccccccccccccccc", Now + IntroductionTicket.Lifetime));
    }
}
