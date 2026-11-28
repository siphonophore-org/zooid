using System;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.Queue;
using Jellyfin.Plugin.Zooid.Services.Queue;
using Jellyfin.Plugin.Zooid.Tasks.Common;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Queue;

/// <summary>
/// A scheduled task's write is guarded while it runs, and afterwards carries the peer's own stamp and never a newer one.
/// </summary>
public sealed class AppliedVersionRecorderTests : IDisposable
{
    private const string PluginVersion = "1.2.3.4";
    private static readonly DateTime PeerEdit = new(2026, 10, 1, 12, 0, 0, DateTimeKind.Utc);

    private readonly QueueTestDatabase _db = new();
    private readonly QueuePeerHandler _peer = new();
    private readonly ApplyGuard _guard = new();
    private readonly VersionStore _versions;
    private readonly AppliedVersionRecorder _recorder;

    /// <summary>
    /// Initializes a new instance of the <see cref="AppliedVersionRecorderTests"/> class.
    /// </summary>
    public AppliedVersionRecorderTests()
    {
        _versions = new VersionStore(_db.Provider, NullLogger<VersionStore>.Instance);
        var resolver = new VersionConflictResolver(_versions, TestIdentity.Create(), new FakeConfigManager { PluginVersion = PluginVersion }, NullLogger<VersionConflictResolver>.Instance);
        _recorder = new AppliedVersionRecorder(_guard, resolver);
    }

    /// <inheritdoc/>
    public void Dispose() => _db.Dispose();

    private ScanSource Source() => new(QueueSamples.Server("peer", ServerMode.Pull), _peer.Client(), 0);

    /// <summary>
    /// A missing collaborator is refused at construction.
    /// True: a wiring mistake fails at startup.
    /// False: it fails inside the first scheduled write.
    /// </summary>
    [Fact]
    public void Constructor_NullCollaborator_Throws()
    {
        var resolver = new VersionConflictResolver(_versions, TestIdentity.Create(), new FakeConfigManager(), NullLogger<VersionConflictResolver>.Instance);

        Assert.Throws<ArgumentNullException>(() => new AppliedVersionRecorder(null!, resolver));
        Assert.Throws<ArgumentNullException>(() => new AppliedVersionRecorder(_guard, null!));
    }

    /// <summary>
    /// A write with no key registers nothing.
    /// True: a row that never matched a local object is written without a guard and without a failure.
    /// False: an empty key throws inside the task, or guards every object of the kind.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Enter_NoKey_ReturnsNull(string? localKey)
    {
        var handle = _recorder.Enter(HintKind.Metadata, localKey!);

        Assert.Null(handle);
    }

    /// <summary>
    /// A write is registered with the guard until its handle is disposed.
    /// True: the save event of a scheduled write is known as an echo and raises no hint.
    /// False: every value a scan copies is announced back to the pool.
    /// </summary>
    [Fact]
    public void Enter_WithAKey_GuardsTheObjectUntilDisposed()
    {
        var key = Guid.NewGuid().ToString("N");
        var guardKey = HintProtocol.GuardKey(HintKind.Metadata, key);

        var handle = _recorder.Enter(HintKind.Metadata, key);
        var during = _guard.IsApplying(guardKey);
        handle!.Dispose();

        Assert.True(during);
        Assert.False(_guard.IsApplying(guardKey));
    }

    /// <summary>
    /// A write registered for a whole kind covers every object of that kind and no other kind.
    /// True: a write with side effects on other items of the same type stays quiet about all of them.
    /// False: the side effects are announced, or a different sync type is silenced too.
    /// </summary>
    [Fact]
    public void EnterAll_ForAKind_GuardsEveryKeyOfThatKindOnly()
    {
        using var handle = _recorder.EnterAll(HintKind.People);

        Assert.True(_guard.IsApplying(HintProtocol.GuardKey(HintKind.People, "ANYONE")));
        Assert.False(_guard.IsApplying(HintProtocol.GuardKey(HintKind.Metadata, "ANYONE")));
    }

    /// <summary>
    /// With no local key or no source nothing is recorded and the peer is not asked.
    /// True: a row that matched nothing here leaves no stamp.
    /// False: a stamp is stored under an empty key, or the task fails on a missing source.
    /// </summary>
    [Theory]
    [InlineData("", true)]
    [InlineData(null, true)]
    [InlineData("local", false)]
    public void Record_NoKeyOrNoSource_RecordsNothing(string? localKey, bool withSource)
    {
        _versions.SetPending(new ObjectVersion { Kind = HintKind.Metadata, Key = "local", ServerId = "peer-id", Timestamp = PeerEdit });
        using var source = Source();

        _recorder.Record(HintKind.Metadata, localKey!, withSource ? source : null);

        Assert.Empty(_peer.Requests);
        Assert.Null(_versions.Get(HintKind.Metadata, "local"));
    }

    /// <summary>
    /// The stamp the scan read with the value is recorded, and the peer is not asked again.
    /// True: the stamp stored belongs to the value that was written.
    /// False: a stale value is stored under whatever newer stamp the peer holds by then.
    /// </summary>
    [Fact]
    public void Record_StampPendingFromTheScan_PromotesItWithoutAskingThePeer()
    {
        _versions.SetPending(new ObjectVersion { Kind = HintKind.Metadata, Key = "local", ServerId = "peer-id", Timestamp = PeerEdit });
        using var source = Source();

        _recorder.Record(HintKind.Metadata, "local", source);

        var stored = _versions.Get(HintKind.Metadata, "local");
        Assert.Equal("peer-id", stored?.ServerId);
        Assert.Equal(PeerEdit, stored?.Timestamp);
        Assert.Empty(_peer.Requests);
    }

    /// <summary>
    /// A value with no pending stamp records nothing and asks nothing.
    /// True: a value the source never stamped leaves none here, so any edit beats it.
    /// False: a copied value is stamped as an edit and wins conflicts it should lose.
    /// </summary>
    [Fact]
    public void Record_NothingPending_RecordsNothing()
    {
        using var source = Source();

        _recorder.Record(HintKind.Metadata, "local", source);

        Assert.Null(_versions.Get(HintKind.Metadata, "local"));
        Assert.Empty(_peer.Requests);
    }
}
