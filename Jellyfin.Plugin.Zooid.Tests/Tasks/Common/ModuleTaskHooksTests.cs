using System;
using System.IO;
using System.Linq;
using Jellyfin.Plugin.Zooid.Configuration;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.ContentSync.Configuration;
using Jellyfin.Plugin.Zooid.Models.MetadataSync;
using Jellyfin.Plugin.Zooid.Models.PeopleSync;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using Jellyfin.Plugin.Zooid.Services.Database;
using Jellyfin.Plugin.Zooid.Services.MetadataSync;
using Jellyfin.Plugin.Zooid.Services.PeopleSync;
using Jellyfin.Plugin.Zooid.Tasks.MetadataSync;
using Jellyfin.Plugin.Zooid.Tasks.PeopleSync;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Jellyfin.Sdk.Generated.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Tasks.Common;

/// <summary>
/// The per-module overrides of the refresh and sync task bases: which rows each module's prune may
/// touch, and what each module marks as applied after a successful apply. The bases are tested on
/// their own. These pin the module-specific answers, reached through probe subclasses of the real tasks.
/// </summary>
public sealed class ModuleTaskHooksTests : IDisposable
{
    private readonly string _tempDir;
    private readonly SyncDatabase _database;
    private readonly FixedProvider _provider;
    private readonly FakeConfigManager _config = new();
    private readonly SourceServer _server;

    public ModuleTaskHooksTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "zooid-hooks-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _database = new SyncDatabase(NullLogger<SyncDatabase>.Instance, _tempDir);
        _provider = new FixedProvider(_database);
        _server = new SourceServer
        {
            Key = "server-a",
            Url = "http://server-a:8096",
            Identity = new Jellyfin.Plugin.Zooid.Models.Configuration.ConnectionIdentity { Accepted = true },
            Mode = ServerMode.Pull,
            LibraryMappings = { new LibraryMapping { SourceLibraryId = "lib-1", LocalRootPath = "/local" } }
        };
        _config.Configuration.Servers.Add(_server);
    }

    public void Dispose()
    {
        _database.Dispose();
        try
        {
            Directory.Delete(_tempDir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private sealed class MetadataRefreshProbe : RefreshMetadataSyncTableTask
    {
        public MetadataRefreshProbe(IPluginConfigurationManager config, MetadataSyncTableManager manager)
            : base(NullLogger<RefreshMetadataSyncTableTask>.Instance, config, new FakeClientFactory(), null!, manager, null!, null!)
        {
        }

        public bool InScope(MetadataSyncItem record) => IsInScope(record);
    }

    private sealed class MetadataSyncProbe : SyncMissingMetadataTask
    {
        public MetadataSyncProbe(IPluginConfigurationManager config, MetadataSyncTableManager manager)
            : base(NullLogger<SyncMissingMetadataTask>.Instance, null!, null!, new FakeClientFactory(), config, null!, manager, null!)
        {
        }

        public void Succeeded(MetadataSyncItem record) => OnApplySucceeded(record);
    }

    private sealed class PeopleSyncProbe : SyncMissingPeopleTask
    {
        public PeopleSyncProbe(IPluginConfigurationManager config, PeopleSyncTableManager manager)
            : base(NullLogger<SyncMissingPeopleTask>.Instance, null!, null!, new FakeClientFactory(), config, manager, null!)
        {
        }

        public void Succeeded(PeopleSyncItem record) => OnApplySucceeded(record);
    }

    // -----------------------------------------------------------------------
    // Prune scope
    // -----------------------------------------------------------------------

    /// <summary>
    /// A metadata row is in scope only while its library mapping is enabled.
    /// True: disabling a mapping keeps its metadata rows and their overrides.
    /// False: toggling a mapping off and on loses every Ignored metadata row in it.
    /// </summary>
    [Fact]
    public void MetadataRefresh_InScope_FollowsTheEnabledLibraryMapping()
    {
        var task = new MetadataRefreshProbe(_config, new MetadataSyncTableManager(_provider, NullLogger<MetadataSyncTableManager>.Instance));
        var row = new MetadataSyncItem { SourceLibraryId = "lib-1", SourceItemId = "item" };

        Assert.True(task.InScope(row));
        Assert.False(task.InScope(new MetadataSyncItem { SourceLibraryId = "lib-other", SourceItemId = "item" }));

        _server.LibraryMappings[0].IsEnabled = false;
        Assert.False(task.InScope(row));
    }

    /// <summary>
    /// A server that is disabled takes its mappings out of scope with it.
    /// True: switching a server off preserves all of its rows.
    /// False: disabling a server prunes the metadata it brought.
    /// </summary>
    [Fact]
    public void MetadataRefresh_DisabledServer_IsOutOfScope()
    {
        var task = new MetadataRefreshProbe(_config, new MetadataSyncTableManager(_provider, NullLogger<MetadataSyncTableManager>.Instance));
        _server.IsEnabled = false;

        Assert.False(task.InScope(new MetadataSyncItem { SourceLibraryId = "lib-1", SourceItemId = "item" }));
    }

    // -----------------------------------------------------------------------
    // What a successful apply marks
    // -----------------------------------------------------------------------

    /// <summary>
    /// Metadata and People mark nothing on success: their categories are marked one by one as each
    /// verifies, so the whole-row default must not run.
    /// True: a category that was not applied this run is compared again next refresh.
    /// False: an unapplied category's synced hash advances and the change is never applied.
    /// </summary>
    [Fact]
    public void MetadataAndPeopleSync_OnApplySucceeded_MarkNoCategory()
    {
        var metadataTask = new MetadataSyncProbe(_config, new MetadataSyncTableManager(_provider, NullLogger<MetadataSyncTableManager>.Instance));
        var metadata = new MetadataSyncItem { SourceLibraryId = "lib-1", SourceItemId = "item" };
        metadata.Metadata.SourceHash = "m";
        metadata.Images.SourceHash = "i";
        metadata.People.SourceHash = "p";

        metadataTask.Succeeded(metadata);

        Assert.Null(metadata.Metadata.SyncedHash);
        Assert.Null(metadata.Images.SyncedHash);
        Assert.Null(metadata.People.SyncedHash);

        var peopleTask = new PeopleSyncProbe(_config, new PeopleSyncTableManager(_provider, NullLogger<PeopleSyncTableManager>.Instance));
        var person = new PeopleSyncItem { PersonName = "Someone" };
        person.Metadata.SourceHash = "m";
        person.Images.SourceHash = "i";

        peopleTask.Succeeded(person);

        Assert.Null(person.Metadata.SyncedHash);
        Assert.Null(person.Images.SyncedHash);
    }

    // -----------------------------------------------------------------------
    // Metadata request shaping
    // -----------------------------------------------------------------------

    /// <summary>
    /// The metadata listing always asks for path, creation date and provider ids, and asks for each
    /// category's fields only when that category is synced. People in particular is left out when off.
    /// True: matching always works, and a library scan without people sync is not slowed by cast lists.
    /// False: rows cannot be matched to local items, or every page carries the full cast for nothing.
    /// </summary>
    [Fact]
    public void BuildRequestedFields_FollowsTheEnabledCategories()
    {
        var config = new PluginConfiguration
        {
            MetadataSyncMetadata = false,
            MetadataSyncGenres = false,
            MetadataSyncTags = false,
            MetadataSyncStudios = false,
            MetadataSyncPeople = false
        };

        var minimal = RefreshMetadataSyncTableTask.BuildRequestedFields(config);
        Assert.Equal(new[] { ItemFields.Path, ItemFields.DateCreated, ItemFields.ProviderIds }, minimal);

        config.MetadataSyncPeople = true;
        config.MetadataSyncTags = true;
        var some = RefreshMetadataSyncTableTask.BuildRequestedFields(config);
        Assert.Contains(ItemFields.People, some);
        Assert.Contains(ItemFields.Tags, some);
        Assert.DoesNotContain(ItemFields.Genres, some);
        Assert.DoesNotContain(ItemFields.Overview, some);

        config.MetadataSyncMetadata = true;
        var full = RefreshMetadataSyncTableTask.BuildRequestedFields(config);
        Assert.Contains(ItemFields.Overview, full);
        Assert.Equal(full.Length, full.Distinct().Count());
    }

    /// <summary>
    /// Series, seasons, albums, artists and box sets are folders to the metadata module, and leaf items are not.
    /// True: folder rows are matched by folder rules and leaf rows by file.
    /// False: a series is matched as a file and never finds its local copy.
    /// </summary>
    [Theory]
    [InlineData(BaseItemDto_Type.Series, true)]
    [InlineData(BaseItemDto_Type.Season, true)]
    [InlineData(BaseItemDto_Type.MusicAlbum, true)]
    [InlineData(BaseItemDto_Type.MusicArtist, true)]
    [InlineData(BaseItemDto_Type.BoxSet, true)]
    [InlineData(BaseItemDto_Type.Movie, false)]
    [InlineData(BaseItemDto_Type.Episode, false)]
    [InlineData(BaseItemDto_Type.Audio, false)]
    [InlineData(null, false)]
    public void IsFolderType_MatchesTheFolderKinds(BaseItemDto_Type? type, bool expected)
        => Assert.Equal(expected, RefreshMetadataSyncTableTask.IsFolderType(type));
}
