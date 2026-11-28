using System;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Connections;

/// <summary>
/// An introduction ticket must prove the introduced server agreed, to that one server, with its own keys.
/// </summary>
public class IntroductionTicketTests
{
    private const string C = "cccccccccccccccccccccccccccccccc";
    private const string A = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// A ticket checks for the server it names, and carries the issuer's genuine identity.
    /// True: an honest introduction passes and C learns B's real keys.
    /// False: no introduction could finish.
    /// </summary>
    [Fact]
    public void IssueCheck_Honest_Passes()
    {
        var b = IdentityKeys.Create(Now.UtcDateTime);

        var ticket = IntroductionTicket.Issue(b, C, A, Now);

        Assert.True(ticket.Check(C, Now));
        Assert.Equal(PublicIdentity.Of(b), ticket.Issuer());
    }

    /// <summary>
    /// Swapping in another key breaks the ticket.
    /// True: the introducer cannot pose as the introduced server.
    /// False: the introducer could sit in the middle.
    /// </summary>
    [Fact]
    public void Check_SwappedKeys_Fails()
    {
        var a = IdentityKeys.Create(Now.UtcDateTime);
        var b = IdentityKeys.Create(Now.UtcDateTime);
        var ticket = IntroductionTicket.Issue(b, C, A, Now);

        Assert.False((ticket with { ExchangePublicKey = a.ExchangePublicKey }).Check(C, Now));
        Assert.False((ticket with { SigningPublicKey = a.SigningPublicKey }).Check(C, Now));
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
        var ticket = IntroductionTicket.Issue(b, C, A, Now);

        Assert.False(ticket.Check("dddddddddddddddddddddddddddddddd", Now));
    }

    /// <summary>
    /// A changed field breaks the signature, and an old ticket expires.
    /// True: tickets cannot be edited or kept forever.
    /// False: an introducer could change fields or reuse old tickets.
    /// </summary>
    [Fact]
    public void Check_ChangedOrExpired_Fails()
    {
        var b = IdentityKeys.Create(Now.UtcDateTime);
        var ticket = IntroductionTicket.Issue(b, C, A, Now);

        Assert.False((ticket with { IntroducerId = "eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee" }).Check(C, Now));
        Assert.False(ticket.Check(C, Now + IntroductionTicket.Lifetime));
    }
}
