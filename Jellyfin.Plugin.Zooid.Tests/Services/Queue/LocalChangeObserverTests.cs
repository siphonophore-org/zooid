using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.Queue;
using Jellyfin.Plugin.Zooid.Services.Queue;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Queue;

/// <summary>
/// The observer announces a file rewritten in place by its new file time, and holds a removal long enough for the new file of a rename to go first.
/// </summary>
public sealed class LocalChangeObserverTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 11, 16, 12, 0, 0, DateTimeKind.Utc);

    private readonly ControllerTestHarness _harness = new();

    /// <inheritdoc/>
    public void Dispose() => _harness.Dispose();

    private static Movie Film(DateTime fileTime, string path = "/media/Movies/Film (2020)/Film (2020).mkv")
        => new() { Id = Guid.NewGuid(), Name = "Film", Path = path, DateModified = fileTime };

    /// <summary>
    /// A file import is a rewrite when the file time is newer than the stamp of the file's last announcement, or recent when it was never announced.
    /// True: a file rewritten at the same path is announced once, and a first scan of an old library announces nothing.
    /// False: a rewrite never reaches other servers, or every refresh announces the whole library again.
    /// </summary>
    [Theory]
    [InlineData("newer than the stamp", true)]
    [InlineData("older than the stamp", false)]
    [InlineData("no stamp, recent", true)]
    [InlineData("no stamp, old", false)]
    [InlineData("not an import", false)]
    [InlineData("a .strm", false)]
    [InlineData("a folder", false)]
    public void IsRewrite_AnnouncesOnlyANewFileTime(string state, bool expected)
    {
        var fileTime = state.Contains("old", StringComparison.Ordinal) ? Now.AddDays(-30) : Now.AddMinutes(-5);
        BaseItem item = state switch
        {
            "a .strm" => Film(fileTime, "/media/Movies/Film/Film.strm"),
            "a folder" => new Folder { Id = Guid.NewGuid(), Path = "/media/Movies/Film", DateModified = fileTime },
            _ => Film(fileTime)
        };
        var stamp = state.StartsWith("no stamp", StringComparison.Ordinal) || state is "a .strm" or "a folder" or "not an import"
            ? null
            : new ObjectVersion { ServerId = "here", Timestamp = state == "newer than the stamp" ? Now.AddHours(-1) : Now };
        var reason = state == "not an import" ? ItemUpdateType.MetadataEdit : ItemUpdateType.MetadataImport;

        Assert.Equal(expected, LocalChangeObserver.IsRewrite(item, reason, stamp, Now));
    }

    /// <summary>
    /// A file that leaves the library waits out the removal hold before it is announced, and it shows in the queue as removed meanwhile.
    /// True: the new file of a rename or a new container reaches a receiver before the old file's removal.
    /// False: a receiver deletes its copy before it hears that the file was only renamed.
    /// </summary>
    [Fact]
    public async Task Removal_IsHeldThenAnnounced()
    {
        _harness.Config.Configuration.Servers.Add(QueueSamples.Server());
        var (_, observer) = _harness.Hints();
        await observer.StartAsync(CancellationToken.None);
        var film = Film(Now, QueueSamples.LocalPath("Film (2020)/Film (2020).mkv"));

        Raise("ItemRemoved", film);
        var held = Assert.Single(observer.Gathering());
        var before = observer.Flush(held.EditedAt + HintProtocol.RemovalHold - TimeSpan.FromSeconds(1));
        var after = observer.Flush(held.EditedAt + HintProtocol.RemovalHold);

        Assert.Equal((HintKind.Content, film.Id, film.Path), (held.Kind, held.ItemId, held.RemovedPath));
        Assert.Equal(held.EditedAt + HintProtocol.RemovalHold, held.Due);
        Assert.Equal((0, 1), (before, after));
        Assert.Empty(observer.Gathering());
        var sent = Assert.Single(_harness.Outbound.GetAll());
        Assert.Equal((HintKind.Content, HintProtocol.ContentRemoved, film.Path), (sent.Kind, sent.ItemType, sent.ItemPath));
        await observer.StopAsync(CancellationToken.None);
    }

    /// <summary>
    /// A file back at the same path within the hold drops the held removal.
    /// True: a file replaced in place at the same name is never announced as removed.
    /// False: a receiver deletes its copy of a file that is still on the source.
    /// </summary>
    [Fact]
    public async Task Removal_FileBackWithinTheHold_IsDropped()
    {
        var (_, observer) = _harness.Hints();
        await observer.StartAsync(CancellationToken.None);
        var film = Film(Now);

        Raise("ItemRemoved", film);
        Raise("ItemAdded", film);

        Assert.DoesNotContain(observer.Gathering(), change => change.RemovedPath is not null);
        Assert.Equal(0, observer.Flush(DateTime.MaxValue));
        await observer.StopAsync(CancellationToken.None);
    }

    /// <summary>
    /// An update that is not a media file import gathers without reading the sync database.
    /// True: the thousands of person and folder updates of a scan cost no database read on Jellyfin's thread.
    /// False: every update of a scan waits on a read of the stamp of a file it is not.
    /// </summary>
    [Fact]
    public async Task ItemUpdated_NotAMediaImport_ReadsNoStamp()
    {
        _harness.Config.Configuration.Servers.Add(QueueSamples.Server());
        var (_, observer) = _harness.Hints();
        await observer.StartAsync(CancellationToken.None);
        _harness.Database.Dispose();

        Raise("ItemUpdated", new Person { Id = Guid.NewGuid(), Name = "Ann Actor" }, ItemUpdateType.MetadataDownload);
        observer.Drain();

        var gathered = Assert.Single(observer.Gathering());
        Assert.Equal(HintKind.People, gathered.Kind);
        await observer.StopAsync(CancellationToken.None);
    }

    /// <summary>
    /// A new file, a rewrite, and a removal return while another write holds the sync database, and are recorded once it is free.
    /// True: a library scan never waits on this plugin's database.
    /// False: every item of a scan waits behind a sync's long write.
    /// </summary>
    [Fact]
    public async Task Events_DatabaseBusy_ReturnAtOnceAndAreRecordedAfter()
    {
        _harness.Config.Configuration.Servers.Add(QueueSamples.Server());
        var (_, observer) = _harness.Hints();
        await observer.StartAsync(CancellationToken.None);
        var added = Film(DateTime.UtcNow, QueueSamples.LocalPath("Added (2020)/Added (2020).mkv"));
        var rewritten = Film(DateTime.UtcNow, QueueSamples.LocalPath("New (2020)/New (2020).mkv"));
        var removed = Film(DateTime.UtcNow, QueueSamples.LocalPath("Gone (2020)/Gone (2020).mkv"));
        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var probe = new QueueStoreProbe(_harness.Provider, NullLogger.Instance);
        var holder = Task.Run(() => probe.RunWrite(_ => { held.Set(); release.Wait(TimeSpan.FromSeconds(20)); }));
        Assert.True(held.Wait(TimeSpan.FromSeconds(10)));

        var events = Task.Run(() =>
        {
            Raise("ItemAdded", added);
            Raise("ItemUpdated", rewritten, ItemUpdateType.MetadataImport);
            Raise("ItemRemoved", removed);
        });
        var returned = await Task.WhenAny(events, Task.Delay(TimeSpan.FromSeconds(5))) == events;
        release.Set();
        await holder;
        await events;
        observer.Drain();

        Assert.True(returned);
        Assert.Equal(
            new[] { added.Id, rewritten.Id, removed.Id }.Order(),
            observer.Gathering().Select(change => change.ItemId).Order());
        Assert.NotNull(_harness.Versions.Get(HintKind.Content, HintProtocol.MetadataKey(added.Id)));
        await observer.StopAsync(CancellationToken.None);
    }

    /// <summary>
    /// An edit someone makes is stamped before its event returns, even when nothing works through the events yet.
    /// True: a peer's older edit arriving right after loses to the one made here.
    /// False: the peer's edit could overwrite a newer one in the moment before it is stamped.
    /// </summary>
    [Fact]
    public async Task HandMadeEdit_IsStampedAtOnce()
    {
        var film = Film(Now);
        var (accessor, http) = InterfaceStub.Create<IHttpContextAccessor>();
        http.Answer("get_HttpContext", _ => new DefaultHttpContext());
        var publisher = new LocalHintPublisher(_harness.Config, _harness.Outbound, _harness.Versions, _harness.OutboundWorker, _harness.Identity, NullLogger<LocalHintPublisher>.Instance);
        using var observer = new LocalChangeObserver(_harness.Library, accessor, _harness.Config, publisher, _harness.OutboundWorker, new ApplyGuard(), _harness.Versions, new HintSuppression(), _harness.InboundWorker, _harness.Identity, NullLogger<LocalChangeObserver>.Instance);
        await observer.StartAsync(CancellationToken.None);
        await observer.StopAsync(CancellationToken.None);

        // The worker has stopped, so only the event itself can stamp.
        Raise("ItemUpdated", film, ItemUpdateType.MetadataEdit);

        Assert.NotNull(_harness.Versions.Get(HintKind.Metadata, HintProtocol.MetadataKey(film.Id)));
    }

    /// <summary>
    /// A stop records the events that still wait and announces what gathered.
    /// True: a change made just before a restart still reaches the other servers.
    /// False: it would be lost with the queue.
    /// </summary>
    [Fact]
    public async Task StopAsync_WorksThroughWhatWaits()
    {
        _harness.Config.Configuration.Servers.Add(QueueSamples.Server());
        var (_, observer) = _harness.Hints();
        await observer.StartAsync(CancellationToken.None);
        var film = Film(DateTime.UtcNow, QueueSamples.LocalPath("Film (2020)/Film (2020).mkv"));
        _harness.LibraryStub.Answer(nameof(ILibraryManager.GetItemById), _ => film);

        Raise("ItemAdded", film);
        await observer.StopAsync(CancellationToken.None);

        Assert.Equal(film.Path, Assert.Single(_harness.Outbound.GetAll()).ItemPath);
        Assert.Equal(0, observer.PendingCount);
    }

    /// <summary>
    /// A scan that adds many files reads the list of libraries once.
    /// True: each new file costs no read of Jellyfin's library folders.
    /// False: a scan of thousands of files reads them from the disk thousands of times.
    /// </summary>
    [Fact]
    public async Task ManyAdded_ReadTheLibrariesOnce()
    {
        _harness.Config.Configuration.Servers.Add(QueueSamples.Server());
        _harness.LibraryStub.Answer(nameof(ILibraryManager.GetVirtualFolders), _ => new List<VirtualFolderInfo> { new() { Name = "Movies", Locations = new[] { QueueSamples.LocalRoot } } });
        var (_, observer) = _harness.Hints();
        await observer.StartAsync(CancellationToken.None);

        for (var i = 0; i < 50; i++)
        {
            Raise("ItemAdded", Film(DateTime.UtcNow, QueueSamples.LocalPath("Film " + i + "/Film.mkv")));
        }

        observer.Drain();

        Assert.Equal(50, observer.Gathering().Count);
        Assert.Equal(1, _harness.LibraryStub.Calls.Count(c => c.Name == nameof(ILibraryManager.GetVirtualFolders)));
        await observer.StopAsync(CancellationToken.None);
    }

    /// <summary>Raises one of the library's item events through the handler the observer subscribed.</summary>
    private void Raise(string eventName, BaseItem item, ItemUpdateType reason = ItemUpdateType.None)
    {
        var handler = (EventHandler<ItemChangeEventArgs>)_harness.LibraryStub.Calls.Last(c => c.Name == "add_" + eventName).Args[0]!;
        handler(null, new ItemChangeEventArgs { Item = item, UpdateReason = reason });
    }
}
