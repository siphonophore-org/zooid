using System;
using System.Linq;
using Jellyfin.Plugin.Zooid.Models.Common;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.ContentSync;
using Jellyfin.Plugin.Zooid.Models.Queue;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Jellyfin.Plugin.Zooid.Services.ContentSync.Tables;
using Jellyfin.Plugin.Zooid.Services.Queue;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Queue;

/// <summary>
/// One local change becomes one hint for each peer that takes changes, maps the object, and has not declined it, and its stamp is recorded here.
/// </summary>
[Collection(QueueStateCollection.Name)]
public sealed class LocalHintPublisherTests : IDisposable
{
    private static readonly IdentityStore Identity = TestIdentity.Create();

    private static readonly string ThisServer = Identity.ServerId();
    private static readonly DateTime Edited = new(2026, 10, 3, 12, 0, 0, DateTimeKind.Utc);

    private readonly QueueTestDatabase _db = new();
    private readonly FakeConfigManager _config = QueueSamples.Config();
    private readonly HintSuppression _suppression = new();
    private readonly VersionStore _versions;
    private readonly OutboundHintStore _outbound;
    private readonly ContentSyncTableManager _content;
    private readonly LocalHintPublisher _publisher;
    private readonly Guid _item = Guid.NewGuid();

    /// <summary>
    /// Initializes a new instance of the <see cref="LocalHintPublisherTests"/> class.
    /// </summary>
    public LocalHintPublisherTests()
    {
        _versions = new VersionStore(_db.Provider, NullLogger<VersionStore>.Instance);
        _outbound = new OutboundHintStore(_db.Provider, NullLogger<OutboundHintStore>.Instance);
        _content = new ContentSyncTableManager(_db.Provider, NullLogger<ContentSyncTableManager>.Instance);
        var worker = new OutboundHintWorker(_outbound, _config, null!, null!, null!, _suppression, null!, NullLogger<OutboundHintWorker>.Instance);
        _publisher = new LocalHintPublisher(_config, _outbound, _versions, worker, Identity, NullLogger<LocalHintPublisher>.Instance, links: null, content: _content);
    }

    /// <inheritdoc/>
    public void Dispose() => _db.Dispose();

    private static string Path => QueueSamples.LocalPath("a.mkv");

    private string ItemKey => HintProtocol.MetadataKey(_item);

    private static ObjectVersion Version() => new() { ServerId = ThisServer, Timestamp = Edited };

    private SourceServer AddPeer(string key = "peer", ServerMode mode = ServerMode.Sync)
    {
        var peer = QueueSamples.Server(key, mode, key + "-id");
        _config.Configuration.Servers.Add(peer);
        return peer;
    }

    /// <summary>
    /// A change published without a stamp is refused, for every kind.
    /// True: a caller's mistake is named.
    /// False: a hint goes out with no version and the peer can never weigh it.
    /// </summary>
    [Fact]
    public void Publish_NullVersion_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => _publisher.PublishMetadata(_item, Path, null!, null));
        Assert.Throws<ArgumentNullException>(() => _publisher.PublishPeople("Jane Doe", _item, null!, null));
        Assert.Throws<ArgumentNullException>(() => _publisher.PublishContent(_item, Path, null!, null));
    }

    /// <summary>
    /// A hand made metadata edit queues one hint for a peer that maps the item, and records its stamp here.
    /// True: the peer hears of the edit with the stamp it was made at, and this server can defend it.
    /// False: the edit waits for a scan, or a later conflict has no stamp to decide on.
    /// </summary>
    [Fact]
    public void PublishMetadata_PeerMapsTheItem_QueuesOneHintAndRecordsTheStamp()
    {
        AddPeer();

        var queued = _publisher.PublishMetadata(_item, Path, Version(), excludePeerKey: null, itemType: "Movie");

        var row = Assert.Single(_outbound.GetAll());
        Assert.Equal(1, queued);
        Assert.Equal("peer", row.PeerKey);
        Assert.Equal(HintKind.Metadata, row.Kind);
        Assert.Equal(ItemKey, row.Key);
        Assert.Equal(ItemKey, row.ItemId);
        Assert.Equal(Path, row.ItemPath);
        Assert.Equal("Movie", row.ItemType);
        Assert.True(row.Recorded);
        Assert.Equal(ThisServer, row.VersionServerId);
        Assert.Equal(Edited, row.VersionTimestamp);
        Assert.StartsWith(ThisServer + ":", row.HintId, StringComparison.Ordinal);
        var stamp = _versions.Get(HintKind.Metadata, ItemKey);
        Assert.Equal(ThisServer, stamp?.ServerId);
        Assert.Equal(Edited, stamp?.Timestamp);
    }

    /// <summary>
    /// A provider's work is queued as unrecorded and leaves no stamp here.
    /// True: any hand made edit, here or on a peer, still beats a scan's result.
    /// False: a metadata refresh stamps itself as an edit and overwrites real edits elsewhere.
    /// </summary>
    [Fact]
    public void PublishMetadata_ProviderWork_QueuesUnrecordedAndStoresNoStamp()
    {
        AddPeer();

        var queued = _publisher.PublishMetadata(_item, Path, Version(), excludePeerKey: null, recorded: false);

        Assert.Equal(1, queued);
        Assert.False(_outbound.GetAll().Single().Recorded);
        Assert.Null(_versions.Get(HintKind.Metadata, ItemKey));
    }

    /// <summary>
    /// A server this one only pulls from, a disabled one, and one with no key are sent nothing.
    /// True: hints go only to servers that take changes from here.
    /// False: rows are queued for servers that will never be sent to.
    /// </summary>
    [Theory]
    [InlineData(ServerMode.Pull, true, "key")]
    [InlineData(ServerMode.Sync, false, "key")]
    [InlineData(ServerMode.Push, true, "")]
    public void PublishMetadata_PeerDoesNotTakeChanges_QueuesNothing(ServerMode mode, bool enabled, string apiKey)
    {
        var peer = AddPeer(mode: mode);
        peer.IsEnabled = enabled;
        peer.Identity = new Jellyfin.Plugin.Zooid.Models.Configuration.ConnectionIdentity { Accepted = !string.IsNullOrWhiteSpace(apiKey) };

        var queued = _publisher.PublishMetadata(_item, Path, Version(), excludePeerKey: null);

        Assert.Equal(0, queued);
        Assert.Empty(_outbound.GetAll());
    }

    /// <summary>
    /// The peer a change came from is left out, in any case of its key, and the others still hear of it.
    /// True: a change is never sent back to the server it was taken from.
    /// False: two servers pass one change back and forth.
    /// </summary>
    [Fact]
    public void PublishMetadata_ExcludedPeer_IsSkippedAndOthersAreTold()
    {
        AddPeer("peer-a", ServerMode.Push);
        AddPeer("peer-b", ServerMode.Sync);

        var queued = _publisher.PublishMetadata(_item, Path, Version(), excludePeerKey: "PEER-A");

        Assert.Equal(1, queued);
        Assert.Equal("peer-b", _outbound.GetAll().Single().PeerKey);
    }

    /// <summary>
    /// An item outside a peer's mapped libraries queues nothing for it, and the stamp is still recorded.
    /// True: a peer is not told about a library it does not sync, and the edit is still defended here.
    /// False: unmapped hints are sent and declined, or the local stamp is lost with them.
    /// </summary>
    [Fact]
    public void PublishMetadata_ItemOutsideThePeersLibraries_QueuesNothingButRecordsTheStamp()
    {
        AddPeer();

        var queued = _publisher.PublishMetadata(_item, "/local/shows/a.mkv", Version(), excludePeerKey: null);

        Assert.Equal(0, queued);
        Assert.Empty(_outbound.GetAll());
        Assert.NotNull(_versions.Get(HintKind.Metadata, ItemKey));
    }

    /// <summary>
    /// An object the peer declined is not queued for it again.
    /// True: a peer that filters an item is not sent every later edit of it.
    /// False: each edit is sent and declined, forever.
    /// </summary>
    [Fact]
    public void PublishMetadata_PeerDeclinedTheObject_QueuesNothing()
    {
        AddPeer();
        _suppression.Note("peer", HintKind.Metadata, ItemKey, HintCode.Filtered, null, DateTime.UtcNow);

        var queued = _publisher.PublishMetadata(_item, Path, Version(), excludePeerKey: null);

        Assert.Equal(0, queued);
        Assert.Empty(_outbound.GetAll());
    }

    /// <summary>
    /// A person's edit goes to every peer that takes changes, named as given, and is stamped under the folded name.
    /// True: the peer finds the person by the name Jellyfin uses, and the stamp matches however the name is cased.
    /// False: people hints are filtered by library and never sent, or the stamp is missed on the next edit.
    /// </summary>
    [Fact]
    public void PublishPeople_PeerTakesChanges_QueuesUnderTheNameAndStampsTheFoldedName()
    {
        var peer = AddPeer();
        peer.LibraryMappings.Clear();
        var person = Guid.NewGuid();
        var name = "Jane Doe " + person.ToString("N");

        var queued = _publisher.PublishPeople(name, person, Version(), excludePeerKey: null);

        var row = Assert.Single(_outbound.GetAll());
        Assert.Equal(1, queued);
        Assert.Equal(HintKind.People, row.Kind);
        Assert.Equal(name, row.Key);
        Assert.Equal(name, row.UserName);
        Assert.Equal(person.ToString("N"), row.ItemId);
        Assert.NotNull(_versions.Get(HintKind.People, HintProtocol.PeopleKey(name)));
    }

    /// <summary>
    /// A person with no name is refused.
    /// True: a nameless person never becomes a hint with an empty key.
    /// False: the peer receives a hint it can only answer as invalid.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void PublishPeople_BlankName_Throws(string name)
    {
        Assert.Throws<ArgumentException>(() => _publisher.PublishPeople(name, _item, Version(), excludePeerKey: null));
    }

    /// <summary>
    /// A new media file is announced under the item's id with its type.
    /// True: a peer learns of a file the moment it appears and can fetch it.
    /// False: new files wait for the peer's next scan.
    /// </summary>
    [Fact]
    public void PublishContent_NewFile_QueuesAContentHint()
    {
        AddPeer();

        var queued = _publisher.PublishContent(_item, Path, Version(), excludePeerKey: null, itemType: "Movie");

        var row = Assert.Single(_outbound.GetAll());
        Assert.Equal(1, queued);
        Assert.Equal(HintKind.Content, row.Kind);
        Assert.Equal(ItemKey, row.Key);
        Assert.Equal(Path, row.ItemPath);
        Assert.Equal("Movie", row.ItemType);
    }

    /// <summary>
    /// A .strm is never announced as content, and leaves no stamp.
    /// True: a pointer file a peer cannot copy is kept out of the queue.
    /// False: peers are told to download a file that is only a link.
    /// </summary>
    [Theory]
    [InlineData("/local/movies/a.strm")]
    [InlineData("/local/movies/a.STRM")]
    public void PublishContent_StrmFile_QueuesNothing(string path)
    {
        AddPeer();

        var queued = _publisher.PublishContent(_item, path, Version(), excludePeerKey: null);

        Assert.Equal(0, queued);
        Assert.Empty(_outbound.GetAll());
        Assert.Null(_versions.Get(HintKind.Content, ItemKey));
    }

    /// <summary>
    /// A file this server was given by a peer is not announced when it arrives, and is announced as removed when it leaves.
    /// True: the peer that owns a file announces it, and a server that only links to this copy still hears it has gone.
    /// False: every synced file is announced again by each server that receives it, or a removal is never heard.
    /// </summary>
    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public void PublishContent_FileSyncedFromAPeer_IsAnnouncedOnlyWhenItLeaves(bool removed, int expected)
    {
        AddPeer();
        _content.Upsert(new SyncItem
        {
            SourceItemId = "source-item",
            SourceLibraryId = "lib",
            LocalLibraryId = "local",
            SourcePath = "/media/movies/a.mkv",
            LocalPath = Path,
            ServerKey = "another-server",
            Status = SyncStatus.Synced,
            StatusDate = DateTime.UtcNow
        });

        var queued = _publisher.PublishContent(_item, Path, Version(), excludePeerKey: null, itemType: "Movie", removed: removed);

        Assert.Equal(expected, queued);
        Assert.Equal(expected, _outbound.GetAll().Count);
        Assert.All(_outbound.GetAll(), row => Assert.Equal(HintProtocol.ContentRemoved, row.ItemType));
    }

    /// <summary>
    /// A file's removal is announced even while the file keeps echoing after applies.
    /// True: a removed file goes from every server.
    /// False: the loop breaker swallows the removal and the file returns from a peer.
    /// </summary>
    [Fact]
    public void PublishContent_RemovalWhileTheLoopBreakerHolds_IsStillAnnounced()
    {
        AddPeer();
        new ApplyGuard().Enter(HintProtocol.GuardKey(HintKind.Content, HintProtocol.MetadataKey(_item))).Dispose();
        int Publish(bool removed) => _publisher.PublishContent(_item, Path, Version(), excludePeerKey: null, itemType: "Movie", removed: removed);
        for (var i = 0; i < LoopBreaker.Limit; i++)
        {
            Publish(removed: false);
        }

        var held = Publish(removed: false);
        var removal = Publish(removed: true);

        Assert.Equal(-1, held);
        Assert.Equal(1, removal);
        Assert.Equal(HintProtocol.ContentRemoved, _outbound.GetAll().Single().ItemType);
    }

    /// <summary>
    /// With no servers configured a change queues nothing and still records its stamp.
    /// True: a server on its own keeps the history of its edits for the day a peer is added.
    /// False: publishing throws inside Jellyfin's save event.
    /// </summary>
    [Fact]
    public void PublishMetadata_NoServersConfigured_QueuesNothing()
    {
        var queued = _publisher.PublishMetadata(_item, Path, Version(), excludePeerKey: null);

        Assert.Equal(0, queued);
        Assert.NotNull(_versions.Get(HintKind.Metadata, ItemKey));
    }

    /// <summary>
    /// A Push connection maps nothing here, and still hears of changes in the libraries offered to it.
    /// True: a server that only sends announces new files and edits as they happen.
    /// False: the other server waits for its next scan for every change.
    /// </summary>
    [Fact]
    public void Publish_PushPeerOfferedTheLibrary_QueuesAHint()
    {
        var library = Guid.NewGuid();
        var peer = AddPeer(mode: ServerMode.Push);
        peer.LibraryMappings.Clear();
        peer.OfferedLibraryIds.Add(library.ToString("N"));
        var (manager, stub) = InterfaceStub.Create<MediaBrowser.Controller.Library.ILibraryManager>();
        stub.Answer(nameof(MediaBrowser.Controller.Library.ILibraryManager.GetVirtualFolders), _ => new System.Collections.Generic.List<MediaBrowser.Model.Entities.VirtualFolderInfo>
        {
            new() { ItemId = library.ToString("N"), Locations = new[] { QueueSamples.LocalRoot } }
        });
        var worker = new OutboundHintWorker(_outbound, _config, null!, null!, null!, _suppression, null!, NullLogger<OutboundHintWorker>.Instance);
        var publisher = new LocalHintPublisher(_config, _outbound, _versions, worker, Identity, NullLogger<LocalHintPublisher>.Instance, links: null, content: _content, library: manager);

        var content = publisher.PublishContent(_item, Path, Version(), excludePeerKey: null);
        var metadata = publisher.PublishMetadata(_item, Path, Version(), excludePeerKey: null);

        Assert.Equal((1, 1), (content, metadata));
        Assert.Equal(new[] { HintKind.Content, HintKind.Metadata }, _outbound.GetAll().Select(r => r.Kind).OrderBy(k => k));
    }
}
