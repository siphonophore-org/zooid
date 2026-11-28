using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.Common;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.ContentSync;
using Jellyfin.Plugin.Zooid.Services.Clients;
using Jellyfin.Plugin.Zooid.Services.ContentSync;
using Jellyfin.Plugin.Zooid.Services.ContentSync.Tables;
using Jellyfin.Plugin.Zooid.Services.Database;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using Jellyfin.Plugin.Zooid.Tasks.Common;
using Jellyfin.Plugin.Zooid.Tasks.ContentSync;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Jellyfin.Sdk.Generated.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Tasks.ContentSync;

/// <summary>
/// A title that no path of its split has room for shows as a No room row, and is taken once a path has room.
/// </summary>
public sealed class UpdateSyncTablesTaskNoRoomTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "zooid-noroom-" + Guid.NewGuid().ToString("N"));
    private readonly SyncDatabase _database;
    private readonly ContentSyncTableManager _manager;
    private readonly FakeConfigManager _config = new();
    private readonly LibraryMapping _mapping;
    private readonly SourceServer _server;
    private long _free;

    /// <summary>
    /// Initializes a new instance of the <see cref="UpdateSyncTablesTaskNoRoomTests"/> class, with one mapping split over two paths.
    /// </summary>
    public UpdateSyncTablesTaskNoRoomTests()
    {
        Directory.CreateDirectory(_tempDir);
        _database = new SyncDatabase(NullLogger<SyncDatabase>.Instance, _tempDir);
        _manager = new ContentSyncTableManager(new FixedProvider(_database), NullLogger<ContentSyncTableManager>.Instance);
        _mapping = new LibraryMapping
        {
            SourceLibraryId = "lib",
            LocalLibraryId = "local",
            SourceRootPath = "/src",
            LocalRootPath = Path.Combine(_tempDir, "a"),
            SplitRootPaths = new List<string> { Path.Combine(_tempDir, "b") }
        };
        _server = new SourceServer { Key = "s", Url = "http://s.test", Identity = new ConnectionIdentity { ServerId = "s", Accepted = true }, Mode = ServerMode.Pull, LibraryMappings = { _mapping } };
        _config.Configuration.Servers.Add(_server);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _database.Dispose();
        try
        {
            Directory.Delete(_tempDir, true);
        }
        catch (IOException)
        {
        }
    }

    /// <summary>
    /// With no room on any path the title shows as an Ignored row that says No room, and the next scan with room takes it as new.
    /// True: an admin sees why a title is missing, and it arrives once room is made.
    /// False: a title would be left out without a word, or stay ignored after room was made.
    /// </summary>
    [Fact]
    public async Task BuildRecord_NoRoom_ShowsThenTakesIt()
    {
        var task = new Probe(_config, _manager, new MappingPaths(new TitlePlacementStore(new FixedProvider(_database), NullLogger<TitlePlacementStore>.Instance), _config, _ => (100L * 1024 * 1024 * 1024, _free)));
        var work = Work();

        _free = 0;
        var waiting = await task.Build(work, new Dictionary<string, SyncItem>());
        Assert.Equal((SyncStatus.Ignored, UpdateSyncTablesTask.NoRoomReason), (waiting!.Status, waiting.Reason));

        _free = 50L * 1024 * 1024 * 1024;
        var taken = await task.Build(work, new Dictionary<string, SyncItem> { [waiting.SourceItemId] = waiting });
        Assert.NotEqual(SyncStatus.Ignored, taken!.Status);
        Assert.Null(taken.Reason);
    }

    private ContentRefreshWork Work()
    {
        var json = "{\"Id\":\"" + Guid.NewGuid().ToString("N") + "\",\"Type\":\"Movie\",\"Path\":\"/src/Film (2020)/Film.mkv\",\"MediaSources\":[{\"Size\":1048576}]}";
        var item = JellyfinJson.Object(Encoding.UTF8.GetBytes(json), BaseItemDto.CreateFromDiscriminatorValue)!;
        var source = new ScanSource(_server, new TaskClientFactory().ClientFor(_server), 0);
        return new ContentRefreshWork(source, _mapping, item, false);
    }

    private sealed class Probe : UpdateSyncTablesTask
    {
        public Probe(IPluginConfigurationManager config, ContentSyncTableManager manager, MappingPaths paths)
            : base(NullLogger<UpdateSyncTablesTask>.Instance, config, manager, new FakeClientFactory(), null!, null!, paths: paths)
        {
        }

        public Task<SyncItem?> Build(ContentRefreshWork work, IReadOnlyDictionary<string, SyncItem> existing)
            => BuildRecordAsync(work, existing, CancellationToken.None);
    }
}
