using System;
using System.Text;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Connections;

/// <summary>
/// A join proof must tie the code's secret to the servers' keys.
/// </summary>
public class JoinProofTests
{
    private static readonly byte[] Secret = Encoding.ASCII.GetBytes("secret-secret-secret-secret");

    private static PublicIdentity New() => PublicIdentity.Of(IdentityKeys.Create(DateTime.UtcNow));

    /// <summary>
    /// Each side's proof matches when worked out again from the same inputs.
    /// True: an honest join passes.
    /// False: no join could finish.
    /// </summary>
    [Fact]
    public void Proofs_SameInputs_Match()
    {
        var host = New();
        var joiner = New();

        Assert.True(JoinProof.Same(JoinProof.Joiner(Secret, host.ServerId, joiner), JoinProof.Joiner(Secret, host.ServerId, joiner)));
        Assert.True(JoinProof.Same(JoinProof.Host(Secret, host, joiner), JoinProof.Host(Secret, host, joiner)));
    }

    /// <summary>
    /// A swapped joiner key breaks the joiner's proof.
    /// True: someone in the middle cannot slip in their own key.
    /// False: a key swap during a join would pass.
    /// </summary>
    [Fact]
    public void Joiner_SwappedKey_Differs()
    {
        var host = New();
        var joiner = New();
        var attacker = New();

        Assert.False(JoinProof.Same(JoinProof.Joiner(Secret, host.ServerId, joiner), JoinProof.Joiner(Secret, host.ServerId, attacker)));
    }

    /// <summary>
    /// A swapped host key breaks the host's proof.
    /// True: the joiner can tell an impostor host.
    /// False: a fake host could answer a join.
    /// </summary>
    [Fact]
    public void Host_SwappedKey_Differs()
    {
        var host = New();
        var joiner = New();
        var attacker = New();

        Assert.False(JoinProof.Same(JoinProof.Host(Secret, host, joiner), JoinProof.Host(Secret, attacker, joiner)));
    }

    /// <summary>
    /// The wrong secret gives another proof, and an empty one never matches.
    /// True: only someone holding the code can join.
    /// False: a guess or a blank would pass.
    /// </summary>
    [Fact]
    public void WrongSecretOrEmpty_Fails()
    {
        var host = New();
        var joiner = New();

        Assert.False(JoinProof.Same(JoinProof.Joiner(Secret, host.ServerId, joiner), JoinProof.Joiner(Encoding.ASCII.GetBytes("other-other-other"), host.ServerId, joiner)));
        Assert.False(JoinProof.Same(JoinProof.Joiner(Secret, host.ServerId, joiner), null));
    }
}
