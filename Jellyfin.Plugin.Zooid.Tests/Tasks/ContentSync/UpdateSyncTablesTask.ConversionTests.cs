using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.Common;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.ContentSync;
using Jellyfin.Plugin.Zooid.Models.ContentSync.Configuration;
using Jellyfin.Plugin.Zooid.Models.Conversion;
using Jellyfin.Plugin.Zooid.Services.Conversion;
using Jellyfin.Plugin.Zooid.Models.Peer;
using Jellyfin.Plugin.Zooid.Services.Clients;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using Jellyfin.Plugin.Zooid.Services.ContentSync.Tables;
using Jellyfin.Plugin.Zooid.Services.Database;
using Jellyfin.Plugin.Zooid.Tasks.Common;
using Jellyfin.Plugin.Zooid.Tasks.ContentSync;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Jellyfin.Sdk.Generated.Models;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Tasks.ContentSync;

/// <summary>
/// The scan's rules for converted copies, where A holds the original, B holds a copy converted from A's, and this server syncs with one or both.
/// A title must end up here once, and a size that differs only because of the conversion must never count as a change.
/// </summary>
public sealed class UpdateSyncTablesTaskConversionTests : IDisposable
{
    private const string Original = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string Passed = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    private const long OriginalSize = 1000;
    private const int ConvertedSize = 40;

    private readonly SyncTempFolder _folder = new("convert-scan");
    private readonly SyncDatabase _database;
    private readonly ContentSyncTableManager _table;
    private readonly FakeConfigManager _config;
    private readonly SourceServer _a;
    private readonly SourceServer _b;
    private readonly Dictionary<string, SourceServerClient> _clients = new();
    private readonly Dictionary<string, List<PeerCopy>> _copies = new();
    private readonly InterfaceStub _library;
    private readonly Probe _task;

    public UpdateSyncTablesTaskConversionTests()
    {
        _database = new SyncDatabase(NullLogger<SyncDatabase>.Instance, _folder.Root);
        _table = new ContentSyncTableManager(new FixedProvider(_database), NullLogger<ContentSyncTableManager>.Instance);
        _config = new FakeConfigManager(_folder.PathOf("tmp"));
        _config.Configuration.EnableContentSync = true;
        _config.Configuration.DownloadNewContentMode = ApprovalMode.Enabled;
        _config.Configuration.ReplaceExistingContentMode = ApprovalMode.Enabled;
        _config.Configuration.MissingContentAction = MissingContentAction.Delete;
        _a = Server("a", new string('1', 32));
        _b = Server("b", new string('2', 32));
        var (library, stub) = InterfaceStub.Create<ILibraryManager>();
        _library = stub;
        _task = new Probe(_config, _table, library);
    }

    private string Here(string name = "Film.mkv") => _folder.PathOf("library", "Film", name);

    public void Dispose()
    {
        foreach (var client in _clients.Values)
        {
            client.Dispose();
        }

        _database.Dispose();
        _folder.Dispose();
    }

    private sealed class Probe(IPluginConfigurationManager config, ContentSyncTableManager manager, ILibraryManager library)
        : UpdateSyncTablesTask(NullLogger<UpdateSyncTablesTask>.Instance, config, manager, new FakeClientFactory(), library, null!)
    {
        private static readonly FieldInfo Listed = typeof(RefreshSyncTaskBase<SyncItem, ContentRefreshWork, string>).GetField("_listedCleanly", BindingFlags.NonPublic | BindingFlags.Instance)!;

        public async Task<List<ContentRefreshWork>> Scan(ContentSyncTableManager table, IEnumerable<string> answered, params ContentRefreshWork[] offers)
        {
            OnRunStarting();
            var listed = (HashSet<string>)Listed.GetValue(this)!;
            listed.Clear();
            listed.UnionWith(answered);
            foreach (var key in answered)
            {
                RecordMappingSeen(key, "lib", 100);
            }

            var existing = table.GetAllStrict().ToDictionary(r => r.SourceItemId, StringComparer.OrdinalIgnoreCase);
            var kept = await DropOffersNotTheirsAsync(offers.ToList(), CancellationToken.None);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var offer in kept)
            {
                if (await BuildRecordAsync(offer, existing, CancellationToken.None) is { } row)
                {
                    seen.Add(row.SourceItemId);
                    DecideStatus(row);
                    table.Upsert(row);
                }
            }

            foreach (var row in existing.Values.Where(r => !answered.Contains(r.ServerKey)))
            {
                seen.Add(row.SourceItemId);
            }

            await PruneStaleAsync(existing, seen, new Progress<double>(), CancellationToken.None);
            return kept;
        }
    }

    private SourceServer Server(string key, string id)
    {
        var server = new SourceServer
        {
            Key = key,
            Url = "http://" + key + ":8096",
            Identity = new ConnectionIdentity { Accepted = true, ServerId = id },
            Mode = ServerMode.Pull,
            LibraryMappings = { new LibraryMapping { SourceLibraryId = "lib", LocalLibraryId = "here", SourceRootPath = "/" + key, LocalRootPath = _folder.PathOf("library") } }
        };
        _copies[key] = new List<PeerCopy>();
        return server;
    }

    private SourceServerClient ClientOf(SourceServer server)
    {
        if (!_clients.TryGetValue(server.Key, out var client))
        {
            var handler = new TaskSourceHandler().On("/Zooid/Peer/Copies", _ => TaskSourceHandler.Json(JsonSerializer.Serialize(new { Copies = _copies[server.Key] })));
            _clients[server.Key] = client = new SourceServerClient(NullLogger<SourceServerClient>.Instance, new HttpClient(handler), server.Url, "0.0.0-test");
        }

        return client;
    }

    private void Connect(params SourceServer[] servers)
    {
        _config.Configuration.Servers.Clear();
        _config.Configuration.Servers.AddRange(servers);
    }

    private ContentRefreshWork Offer(SourceServer server, string id, long size, string name = "Film.mkv", long? runTime = null)
        => new(new ScanSource(server, ClientOf(server), 0), server.LibraryMappings[0], new BaseItemDto
        {
            Id = Guid.ParseExact(id, "N"),
            Path = "/" + server.Key + "/Film/" + name,
            Type = BaseItemDto_Type.Movie,
            RunTimeTicks = runTime,
            MediaSources = new List<MediaSourceInfo> { new() { Path = "/" + server.Key + "/Film/" + name, Size = size } }
        });

    /// <summary>B's copy of A's film, converted to an MP4.</summary>
    private ContentRefreshWork PassedOn(long size = ConvertedSize, string id = Passed, string original = "Film.mkv")
    {
        _copies["b"].Add(new PeerCopy { Path = "/b/Film/Film.mp4", OriginServerId = _a.PeerId, Converted = true, OriginalPath = "/b/Film/" + original });
        return Offer(_b, id, size, "Film.mp4");
    }

    /// <summary>B's converted copy of an original that was an MP4 already. With the same paths on both servers, Jellyfin gives both files one id.</summary>
    private ContentRefreshWork PassedOnUnderOneId() => PassedOn(id: Original, original: "Film.mp4");

    private SyncItem Hold(SourceServer server, string id, bool ownConversion, string name = "Film.mp4", bool withFile = true)
    {
        if (withFile)
        {
            _folder.Write(Path.Combine("library", "Film", name), new string('c', ConvertedSize));
        }

        _table.Upsert(new SyncItem
        {
            SourceLibraryId = "lib",
            LocalLibraryId = "here",
            SourceItemId = id,
            SourcePath = "/" + server.Key + "/Film/" + (ownConversion ? "Film.mkv" : name),
            SourceSize = ownConversion ? OriginalSize : ConvertedSize,
            ConvertedSize = ConvertedSize,
            ConvertedFrom = ownConversion ? OriginalSize : 0,
            SourceCreateDate = DateTime.UtcNow,
            LocalPath = Here(name),
            Status = SyncStatus.Synced,
            StatusDate = DateTime.UtcNow,
            ServerKey = server.Key,
            OriginServerId = _a.PeerId
        });
        return _table.GetByKey(id)!;
    }

    private SyncItem Only() => Assert.Single(_table.GetAllStrict());

    /// <summary>
    /// A converted copy is scanned again and again while its original stays the same.
    /// True: its smaller size and other extension never read as a change, so nothing is downloaded, renamed, or removed.
    /// False: every scan would fetch the file again.
    /// </summary>
    [Fact]
    public async Task OwnConversion_SourceUnchanged_StaysSyncedAcrossScans()
    {
        Connect(_a);
        Hold(_a, Original, ownConversion: true);

        for (var i = 0; i < 3; i++)
        {
            await _task.Scan(_table, ["a"], Offer(_a, Original, OriginalSize));
        }

        Assert.Equal(SyncStatus.Synced, Only().Status);
        Assert.Equal(Here("Film.mp4"), Only().LocalPath);
        Assert.True(File.Exists(Here("Film.mp4")));
    }

    /// <summary>
    /// The original behind a converted copy is replaced on the source.
    /// True: the copy is queued again, and follows Changed files when that is off or asks first.
    /// False: this server would keep a copy of a file that no longer exists.
    /// </summary>
    [Theory]
    [InlineData(ApprovalMode.Enabled, SyncStatus.Queued)]
    [InlineData(ApprovalMode.RequireApproval, SyncStatus.Pending)]
    [InlineData(ApprovalMode.Disabled, SyncStatus.Synced)]
    public async Task OwnConversion_SourceReplaced_FollowsChangedFiles(ApprovalMode mode, SyncStatus expected)
    {
        _config.Configuration.ReplaceExistingContentMode = mode;
        Connect(_a);
        Hold(_a, Original, ownConversion: true);

        await _task.Scan(_table, ["a"], Offer(_a, Original, OriginalSize + 1));
        await _task.Scan(_table, ["a"], Offer(_a, Original, OriginalSize + 1));

        Assert.Equal(expected, Only().Status);
        Assert.Equal(Here("Film.mp4"), Only().LocalPath);
    }

    /// <summary>
    /// The original behind a converted copy is renamed on the source.
    /// True: the copy is renamed here and keeps its own extension.
    /// False: an MP4 would get an .mkv name, or a second copy would arrive.
    /// </summary>
    [Fact]
    public async Task OwnConversion_SourceRenamed_MovesTheCopyWithItsExtension()
    {
        Connect(_a);
        Hold(_a, Original, ownConversion: true);

        await _task.Scan(_table, ["a"], Offer(_a, Original, OriginalSize, "Film 2.mkv"));

        Assert.Equal(SyncStatus.Synced, Only().Status);
        Assert.Equal(Here("Film 2.mp4"), Only().LocalPath);
        Assert.True(File.Exists(Here("Film 2.mp4")));
    }

    /// <summary>
    /// A, B, and this server are all connected, and B offers a converted copy of a title A offers as the original.
    /// True: only A's file counts, scan after scan, whichever server is listed first.
    /// False: the two sizes would take turns replacing each other, or both files would arrive.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OriginalAndPassedOnCopyOffered_OnlyTheOriginalArrives(bool aFirst)
    {
        Connect(_a, _b);
        var offers = new[] { Offer(_a, Original, OriginalSize), PassedOn() };
        offers = aFirst ? offers : offers.Reverse().ToArray();

        await _task.Scan(_table, ["a", "b"], offers);
        await _task.Scan(_table, ["a", "b"], offers);

        Assert.Equal(Original, Only().SourceItemId);
        Assert.Equal(Here(), Only().LocalPath);
        Assert.False(Only().IsConverted);
    }

    /// <summary>
    /// A is away while B still offers its converted copy of a title this server took from A.
    /// True: the copy here stays as it is, converted or not.
    /// False: an outage would bring in B's file beside it or in its place.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OriginAway_PassedOnCopyOffered_ChangesNothing(bool converted)
    {
        Connect(_a, _b);
        if (converted)
        {
            Hold(_a, Original, ownConversion: true);
        }
        else
        {
            _folder.Write(Path.Combine("library", "Film", "Film.mkv"), new string('o', (int)OriginalSize));
            var row = Hold(_a, Original, ownConversion: true, withFile: false);
            row.ClearConversion();
            row.LocalPath = Here();
            _table.Upsert(row);
        }

        var kept = await _task.Scan(_table, ["b"], PassedOn());

        Assert.Empty(kept);
        Assert.Equal(Original, Only().SourceItemId);
        Assert.Equal(SyncStatus.Synced, Only().Status);
    }

    /// <summary>
    /// A is away, and A's original and B's converted copy have one name and one id. This server holds A's file as it is, converted, or as a link.
    /// True: the row stays A's, with A's size.
    /// False: an outage would put B's smaller copy in the place of the original.
    /// </summary>
    [Theory]
    [InlineData(true, StorageMode.Copy)]
    [InlineData(false, StorageMode.Copy)]
    [InlineData(false, StorageMode.Link)]
    public async Task OriginAway_OneIdForBothFiles_ChangesNothing(bool converted, StorageMode mode)
    {
        Connect(_b, _a);
        var row = Hold(_a, Original, ownConversion: true);
        row.SourcePath = "/a/Film/Film.mp4";
        if (!converted)
        {
            row.ClearConversion();
            row.StorageMode = mode;
            row.LocalPath = mode == StorageMode.Link ? Here("Film.strm") : row.LocalPath;
            _b.LibraryMappings[0].StorageMode = mode;
        }

        _table.Upsert(row);

        var kept = await _task.Scan(_table, ["b"], PassedOnUnderOneId());

        Assert.Empty(kept);
        Assert.Equal("a", Only().ServerKey);
        Assert.Equal(OriginalSize, Only().SourceSize);
        Assert.Equal(SyncStatus.Synced, Only().Status);
    }

    /// <summary>
    /// A's original and B's converted copy have one id and are both offered, with B listed first, to a server that has neither and to one that holds B's copy.
    /// True: the one row is A's and is queued at A's size.
    /// False: the higher ranked server's smaller copy would win, or stay.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OneIdForBothFiles_TheOriginalWins(bool holdsTheCopy)
    {
        if (holdsTheCopy)
        {
            Hold(_b, Original, ownConversion: false);
        }

        Connect(_b, _a);

        await _task.Scan(_table, ["a", "b"], PassedOnUnderOneId(), Offer(_a, Original, OriginalSize, "Film.mp4"));

        Assert.Equal("a", Only().ServerKey);
        Assert.Equal(OriginalSize, Only().SourceSize);
        Assert.Equal(SyncStatus.Queued, Only().Status);
    }

    /// <summary>
    /// A converted copy made by A is here, and B offers another original under the same id, first while A is away and then once A has given the title up.
    /// True: the outage changes nothing, and the row moves only after it.
    /// False: an outage would fetch B's file over a copy that is still good.
    /// </summary>
    [Fact]
    public async Task OneIdForTwoOriginals_RowMovesOnlyOnceItsServerGaveItUp()
    {
        var row = Hold(_a, Original, ownConversion: true);
        row.SourcePath = "/a/Film/Film.mp4";
        _table.Upsert(row);
        Connect(_b, _a);
        var other = Offer(_b, Original, OriginalSize + 5, "Film.mp4");

        await _task.Scan(_table, ["b"], other);
        Assert.Equal("a", Only().ServerKey);
        Assert.Equal(SyncStatus.Synced, Only().Status);

        await _task.Scan(_table, ["a", "b"], other);
        Assert.Equal("b", Only().ServerKey);
        Assert.Equal(SyncStatus.Queued, Only().Status);
    }

    /// <summary>
    /// A is away while B offers its converted copy of a title this server does not hold yet.
    /// True: the title waits for A.
    /// False: a smaller copy would arrive during an outage, only to be replaced after it.
    /// </summary>
    [Fact]
    public async Task OriginAway_TitleNotHere_WaitsForTheOrigin()
    {
        Connect(_a, _b);

        await _task.Scan(_table, ["b"], PassedOn());

        Assert.Empty(_table.GetAllStrict());
    }

    /// <summary>
    /// This server is connected to B alone, which passes on its converted copy.
    /// True: the copy is queued and, once here, stays settled.
    /// False: a server with no connection to A would never get the title.
    /// </summary>
    [Fact]
    public async Task NoConnectionToTheOrigin_TakesThePassedOnCopy()
    {
        Connect(_b);
        var offer = PassedOn();

        await _task.Scan(_table, ["b"], offer);
        Assert.Equal(SyncStatus.Queued, Only().Status);
        Assert.Equal(Here("Film.mp4"), Only().LocalPath);

        Hold(_b, Passed, ownConversion: false);
        await _task.Scan(_table, ["b"], offer);
        Assert.Equal(SyncStatus.Synced, Only().Status);
    }

    /// <summary>
    /// B and C both pass on a converted copy, and only C's is in the settings wanted here. Later B's would be the better one.
    /// True: C's is taken whatever order they are offered in, and a copy that is here is never traded for another.
    /// False: this server would take the wrong one, or swap between the two at every scan.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TwoPassedOnCopies_TheWantedOneStays(bool bFirst)
    {
        var c = Server("c", new string('3', 32));
        Connect(_b, c);
        _config.Configuration.ConversionProfile = ConversionProfile.Modern;
        var wanted = ConversionProfiles.FormatText(ConversionProfiles.WishOf(_config.Configuration), false)!;
        var ofB = PassedOn();
        _copies["c"].Add(new PeerCopy { Path = "/c/Film/Film.mp4", OriginServerId = _a.PeerId, Converted = true, Conversion = new ConversionRecord(OriginalSize, wanted) });
        var ofC = Offer(c, new string('c', 32), ConvertedSize, "Film.mp4");
        var offers = bFirst ? new[] { ofB, ofC } : new[] { ofC, ofB };

        await _task.Scan(_table, ["b", "c"], offers);
        Assert.Equal("c", Only().ServerKey);

        Hold(c, new string('c', 32), ownConversion: false);
        _config.Configuration.ConversionProfile = ConversionProfile.Compatible;
        foreach (var _ in Enumerable.Range(0, 3))
        {
            await _task.Scan(_table, ["b", "c"], offers);
            Assert.Equal(("c", SyncStatus.Synced), (Only().ServerKey, Only().Status));
        }
    }

    /// <summary>
    /// This server took B's converted copy, then connects to A, which offers the original.
    /// True: the one row moves to A's file and is queued to be replaced, and the copy stays in place until then.
    /// False: the original would arrive beside the copy, or the copy would be removed before the original is here.
    /// </summary>
    [Fact]
    public async Task ConnectsToTheOriginLater_TheSameRowMovesToTheOriginal()
    {
        Connect(_b);
        var id = Hold(_b, Passed, ownConversion: false).Id;
        Connect(_a, _b);

        await _task.Scan(_table, ["a", "b"], Offer(_a, Original, OriginalSize), PassedOn());

        var row = Only();
        Assert.Equal(id, row.Id);
        Assert.Equal(Original, row.SourceItemId);
        Assert.Equal("a", row.ServerKey);
        Assert.Equal(SyncStatus.Queued, row.Status);
        Assert.Equal(0, row.ConvertedFrom);
        Assert.True(File.Exists(Here("Film.mp4")));
    }

    /// <summary>
    /// The same move while Changed files is off.
    /// True: the copy stays settled under A's file, scan after scan, and is never removed.
    /// False: the title would be lost, or fetched against the setting.
    /// </summary>
    [Fact]
    public async Task ConnectsToTheOriginLater_ChangedFilesOff_KeepsTheCopy()
    {
        _config.Configuration.ReplaceExistingContentMode = ApprovalMode.Disabled;
        Hold(_b, Passed, ownConversion: false);
        Connect(_a, _b);
        var passed = PassedOn();

        await _task.Scan(_table, ["a", "b"], Offer(_a, Original, OriginalSize), passed);
        await _task.Scan(_table, ["a", "b"], Offer(_a, Original, OriginalSize), passed);

        Assert.Equal(Original, Only().SourceItemId);
        Assert.Equal(SyncStatus.Synced, Only().Status);
        Assert.True(File.Exists(Here("Film.mp4")));
    }

    /// <summary>
    /// A title the user set to ignored is held as a passed on copy when the original shows up.
    /// True: the row stays ignored and nothing new arrives.
    /// False: an ignored title would come back under another server's name.
    /// </summary>
    [Fact]
    public async Task OriginalShowsUp_IgnoredCopy_StaysIgnored()
    {
        var row = Hold(_b, Passed, ownConversion: false);
        row.Status = SyncStatus.Ignored;
        _table.Upsert(row);
        Connect(_a, _b);

        await _task.Scan(_table, ["a", "b"], Offer(_a, Original, OriginalSize), PassedOn());

        Assert.Equal(Passed, Only().SourceItemId);
        Assert.Equal(SyncStatus.Ignored, Only().Status);
    }

    /// <summary>
    /// Another server offers the same original while the server the converted copy was made by is away, and then once it is back without the title.
    /// True: an outage moves nothing, and a title its server gave up moves without a download since the original is the same size.
    /// False: an outage would move every row to the other server.
    /// </summary>
    [Fact]
    public async Task OtherServerOffersTheOriginal_RowMovesOnlyOnceItsServerGaveItUp()
    {
        Hold(_a, Original, ownConversion: true);
        Connect(_a, _b);
        var other = Offer(_b, Passed, OriginalSize);

        await _task.Scan(_table, ["b"], other);
        Assert.Equal(Original, Only().SourceItemId);

        await _task.Scan(_table, ["a", "b"], other);
        Assert.Equal(Passed, Only().SourceItemId);
        Assert.Equal("b", Only().ServerKey);
        Assert.Equal(SyncStatus.Synced, Only().Status);
        Assert.True(File.Exists(Here("Film.mp4")));
    }

    /// <summary>
    /// The source replaces the original by a file in the container the copy here has, under a new id.
    /// True: the row follows the new file and is queued, and the copy is not removed from under it.
    /// False: the old row's removal would delete the file the new row has just written.
    /// </summary>
    [Fact]
    public async Task SourceSwapsContainer_ToTheCopysName_KeepsOneRow()
    {
        Connect(_a);
        Hold(_a, Original, ownConversion: true);

        await _task.Scan(_table, ["a"], Offer(_a, Passed, 900, "Film.mp4"));

        Assert.Equal(Passed, Only().SourceItemId);
        Assert.Equal(SyncStatus.Queued, Only().Status);
        Assert.Equal(Here("Film.mp4"), Only().LocalPath);
    }

    /// <summary>
    /// The source holds both Film.mkv, whose converted copy is here as Film.mp4, and a Film.mp4 of its own.
    /// True: the second file is passed over, and the copy stays what it is.
    /// False: both would write to one path and replace each other at every sync.
    /// </summary>
    [Fact]
    public async Task SourceHoldsBothContainers_TheSecondIsPassedOver()
    {
        Connect(_a);
        Hold(_a, Original, ownConversion: true);

        await _task.Scan(_table, ["a"], Offer(_a, Original, OriginalSize), Offer(_a, Passed, 900, "Film.mp4"));

        Assert.Equal(Original, Only().SourceItemId);
        Assert.Equal(SyncStatus.Synced, Only().Status);
    }

    /// <summary>
    /// This server has its own file of a title B offers as a converted copy.
    /// True: the offer is left out.
    /// False: the title would show twice here.
    /// </summary>
    [Fact]
    public async Task OwnFileHere_PassedOnCopyOffered_IsLeftOut()
    {
        Connect(_b);
        _folder.Write(Path.Combine("library", "Film", "Film.mkv"));

        await _task.Scan(_table, ["b"], PassedOn());

        Assert.Empty(_table.GetAllStrict());
    }

    /// <summary>
    /// Two servers pass on converted copies of one title in different containers.
    /// True: one arrives, and the one already here stays the chosen one.
    /// False: both would arrive under two extensions.
    /// </summary>
    [Fact]
    public async Task TwoPassedOnCopies_KeepsTheOneHere()
    {
        Connect(_a, _b);
        var origin = new string('9', 32);
        _copies["a"].Add(new PeerCopy { Path = "/a/Film/Film.mkv", OriginServerId = origin, Converted = true });
        _copies["b"].Add(new PeerCopy { Path = "/b/Film/Film.mp4", OriginServerId = origin, Converted = true });
        Hold(_b, Passed, ownConversion: false);

        await _task.Scan(_table, ["a", "b"], Offer(_a, Original, 50), Offer(_b, Passed, ConvertedSize, "Film.mp4"));

        Assert.Equal(Passed, Only().SourceItemId);
        Assert.Equal(SyncStatus.Synced, Only().Status);
    }

    /// <summary>
    /// A song and a video share a name.
    /// True: the two are separate titles, so both arrive.
    /// False: a soundtrack's file would be taken for the film's copy.
    /// </summary>
    [Fact]
    public async Task SongAndVideoOfOneName_AreTwoTitles()
    {
        Connect(_b);
        Hold(_b, Original, ownConversion: false, name: "Film.m4a");

        await _task.Scan(_table, ["b"], PassedOn(), Offer(_b, Original, ConvertedSize, "Film.m4a"));

        Assert.Equal(2, _table.GetAllStrict().Count);
    }

    /// <summary>
    /// The table was reset and a converted copy is still on disk, with the same running time as the original or another one.
    /// True: a file of the same length is taken as the copy with its origin noted, and any other file is not.
    /// False: a reset would fetch every title again beside its copy, or claim a file that is something else.
    /// </summary>
    [Theory]
    [InlineData(60, ConversionProfile.Compatible, true)]
    [InlineData(600, ConversionProfile.Compatible, false)]
    [InlineData(60, ConversionProfile.Original, false)]
    public async Task AfterAReset_ACopyOfTheSameLengthIsTaken(int seconds, ConversionProfile profile, bool taken)
    {
        _config.Configuration.ConversionProfile = profile;
        Connect(_a);
        _folder.Write(Path.Combine("library", "Film", "Film.mp4"), new string('c', ConvertedSize));
        _library.Answer(nameof(ILibraryManager.FindByPath), _ => new MediaBrowser.Controller.Entities.Movies.Movie { RunTimeTicks = TimeSpan.FromSeconds(seconds).Ticks });
        var offer = Offer(_a, Original, OriginalSize, runTime: TimeSpan.FromSeconds(60.5).Ticks);

        await _task.Scan(_table, ["a"], offer);
        await _task.Scan(_table, ["a"], offer);

        var row = Only();
        Assert.Equal(taken ? SyncStatus.Synced : SyncStatus.Queued, row.Status);
        Assert.Equal(taken ? Here("Film.mp4") : Here(), row.LocalPath);
        Assert.Equal(taken ? ConvertedSize : 0, row.ConvertedSize);
        Assert.Equal(taken ? _a.PeerId : null, row.OriginServerId);
    }

    /// <summary>
    /// A converted copy's original leaves its source.
    /// True: the copy follows Removed files as any copy does.
    /// False: converted copies would stay behind for good.
    /// </summary>
    [Fact]
    public async Task OriginalRemoved_TheCopyIsScheduledForRemoval()
    {
        Connect(_a);
        Hold(_a, Original, ownConversion: true);

        await _task.Scan(_table, ["a"]);

        Assert.Equal(SyncStatus.Deleting, Only().Status);
    }
}
