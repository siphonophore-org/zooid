using System;
using System.Text;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Connections;

/// <summary>
/// A join proof must tie the code's secret to both servers' keys.
/// </summary>
public class JoinProofTests
{
    private static readonly byte[] Secret = Encoding.ASCII.GetBytes("secret-secret-secret-secret");

    /// <summary>
    /// A proof checks with the same secret and keys.
    /// True: an honest join passes.
    /// False: no join could finish.
    /// </summary>
    [Fact]
    public void MakeCheck_SameInputs_Passes()
    {
        var host = PublicIdentity.Of(IdentityKeys.Create(DateTime.UtcNow));
        var joiner = PublicIdentity.Of(IdentityKeys.Create(DateTime.UtcNow));

        var proof = JoinProof.Make(Secret, JoinProof.Joiner, host, joiner);

        Assert.True(JoinProof.Check(Secret, JoinProof.Joiner, host, joiner, proof));
    }

    /// <summary>
    /// A swapped key breaks the proof.
    /// True: someone in the middle cannot slip in their own key.
    /// False: a key swap during a join would pass.
    /// </summary>
    [Fact]
    public void Check_SwappedKey_Fails()
    {
        var host = PublicIdentity.Of(IdentityKeys.Create(DateTime.UtcNow));
        var joiner = PublicIdentity.Of(IdentityKeys.Create(DateTime.UtcNow));
        var attacker = PublicIdentity.Of(IdentityKeys.Create(DateTime.UtcNow));
        var proof = JoinProof.Make(Secret, JoinProof.Joiner, host, joiner);

        Assert.False(JoinProof.Check(Secret, JoinProof.Joiner, host, attacker, proof));
    }

    /// <summary>
    /// A proof for one side does not pass as the other's.
    /// True: the host cannot echo the joiner's proof back.
    /// False: a reflected proof would pass.
    /// </summary>
    [Fact]
    public void Check_OtherSide_Fails()
    {
        var host = PublicIdentity.Of(IdentityKeys.Create(DateTime.UtcNow));
        var joiner = PublicIdentity.Of(IdentityKeys.Create(DateTime.UtcNow));
        var proof = JoinProof.Make(Secret, JoinProof.Joiner, host, joiner);

        Assert.False(JoinProof.Check(Secret, JoinProof.Host, host, joiner, proof));
    }

    /// <summary>
    /// The wrong secret fails.
    /// True: only someone holding the code can join.
    /// False: a guess would pass.
    /// </summary>
    [Fact]
    public void Check_WrongSecret_Fails()
    {
        var host = PublicIdentity.Of(IdentityKeys.Create(DateTime.UtcNow));
        var joiner = PublicIdentity.Of(IdentityKeys.Create(DateTime.UtcNow));
        var proof = JoinProof.Make(Secret, JoinProof.Joiner, host, joiner);

        Assert.False(JoinProof.Check(Encoding.ASCII.GetBytes("other-other-other-other"), JoinProof.Joiner, host, joiner, proof));
    }
}
