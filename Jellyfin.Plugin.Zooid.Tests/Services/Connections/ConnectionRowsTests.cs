using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Jellyfin.Plugin.Zooid.Models.Common;
using Jellyfin.Plugin.Zooid.Models.ContentSync;
using Jellyfin.Plugin.Zooid.Models.MetadataSync;
using Jellyfin.Plugin.Zooid.Models.PeopleSync;
using Jellyfin.Plugin.Zooid.Models.Queue;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using MediaBrowser.Model.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Connections;

/// <summary>
/// Forgetting a disconnected connection removes its rows, hints, and links, and leaves every other connection's rows and every copied file alone.
/// </summary>
public sealed class ConnectionRowsTests : IDisposable
{
    private const string Gone = "gone";
    private const string Kept = "kept";
    private const string Other = "A1A1A1A1A1A1A1A1A1A1A1A1A1A1A1A1";

    private readonly ControllerTestHarness _harness = new();

    /// <inheritdoc/>
    public void Dispose() => _harness.Dispose();

    /// <summary>
    /// Forgetting an entry removes its rows from every table and reports how many went from each.
    /// True: nothing of the forgotten server is left to sync, and the counts match what was there.
    /// False: rows of a removed server would keep syncing against a server that is no longer listed.
    /// </summary>
    [Fact]
    public void Forget_EntryWithRowsEverywhere_RemovesThemAndCountsEach()
    {
        Seed(Gone);
        Seed(Kept);

        var removed = Rows().Forget(Gone, Other);

        Assert.Equal(1, removed.Content);
        Assert.Equal(1, removed.Metadata);
        Assert.Equal(1, removed.People);
        Assert.Equal(1, removed.Hints);
    }

    /// <summary>
    /// Forgetting one entry leaves another entry's rows and hints in place.
    /// True: each table still holds the other server's row.
    /// False: removing one server would wipe every server's sync state.
    /// </summary>
    [Fact]
    public void Forget_AnotherEntrysRows_AreKept()
    {
        Seed(Gone);
        Seed(Kept);

        Rows().Forget(Gone, Other);

        Assert.Equal(Kept, Assert.Single(_harness.Content.GetAllStrict()).ServerKey);
        Assert.Equal(Kept, Assert.Single(_harness.Metadata.GetAllStrict()).ServerKey);
        Assert.Equal(Kept, Assert.Single(_harness.People.GetAllStrict()).ServerKey);
        Assert.Equal(Kept, Assert.Single(_harness.Outbound.GetAll()).PeerKey);
    }

    /// <summary>
    /// The hints a cut connection sent go with the hints owed to it, and another server's hints stay.
    /// True: nothing a cut connection sent is applied later.
    /// False: a cut connection's hints would still change this server.
    /// </summary>
    [Fact]
    public void Forget_HintsItSent_Go()
    {
        Seed(Gone);
        _harness.Inbound.Enqueue(Hint(ControllerTestHarness.PeerId));
        _harness.Inbound.Enqueue(Hint(Other));

        var removed = Rows().Forget(Gone, ControllerTestHarness.PeerId);

        Assert.Equal(2, removed.Hints);
        Assert.Equal(1, _harness.Inbound.Count());
    }

    /// <summary>
    /// A key with no rows anywhere counts zeroes.
    /// True: forgetting a connection twice, or one never synced, is harmless.
    /// False: cutting a connection that had no rows would fail.
    /// </summary>
    [Fact]
    public void Forget_UnknownKey_AnswersZeroes()
    {
        Seed(Kept);

        var removed = Rows().Forget("never-seen", ControllerTestHarness.PeerId);

        Assert.Equal(0, removed.Content + removed.Metadata + removed.People + removed.Hints);
        Assert.Equal(1, _harness.Content.Count());
    }

    /// <summary>
    /// A forgotten entry's link files under a library folder are deleted, and its copies are left on disk.
    /// True: no dead link stays in the library, and a downloaded file is never removed.
    /// False: the library would keep links that play nothing, or forgetting a server would delete media.
    /// </summary>
    [Fact]
    public void Forget_WithTheLibraryManager_DeletesLinksAndLeavesCopies()
    {
        var root = Path.Combine(_harness.TempDir, "library");
        var link = WriteLink(Path.Combine(root, "Film (2020)", "Film (2020).strm"));
        var copy = Path.Combine(root, "Other (2021)", "Other (2021).mkv");
        Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
        File.WriteAllText(copy, "media");
        _harness.Content.Upsert(ContentRow(Gone, "link-1", link, StorageMode.Link));
        _harness.Content.Upsert(ContentRow(Gone, "copy-1", copy, StorageMode.Copy));
        _harness.LibraryStub.Answer("GetVirtualFolders", _ => new List<VirtualFolderInfo> { new() { Locations = new[] { root } } });

        Rows().Forget(Gone, Other);

        Assert.False(File.Exists(link));
        Assert.True(File.Exists(copy));
        Assert.Equal(0, _harness.Content.Count());
    }

    /// <summary>
    /// Link files stay on disk when the link lies outside every library folder, and when the row belongs to another connection.
    /// True: only a link of the cut connection inside a library folder is ever deleted.
    /// False: cutting a connection could delete files outside the library or another connection's links.
    /// </summary>
    [Theory]
    [InlineData(false, Gone)]
    [InlineData(true, Kept)]
    public void Forget_OutsideTheLibraryOrAnotherConnection_LeavesTheLinkFile(bool insideRoot, string rowKey)
    {
        var root = Path.Combine(_harness.TempDir, "library");
        Directory.CreateDirectory(root);
        var link = WriteLink(Path.Combine(insideRoot ? root : Path.Combine(_harness.TempDir, "elsewhere"), "Film (2020)", "Film (2020).strm"));
        _harness.Content.Upsert(ContentRow(rowKey, "link-1", link, StorageMode.Link));
        _harness.LibraryStub.Answer("GetVirtualFolders", _ => new List<VirtualFolderInfo> { new() { Locations = new[] { root } } });

        Rows().Forget(Gone, Other);

        Assert.True(File.Exists(link));
    }

    /// <summary>
    /// A user's own .strm that a link row points at is not deleted.
    /// True: only a file that holds this server's link URL counts as a link to remove.
    /// False: forgetting a server would delete a file the user put in a link's place.
    /// </summary>
    [Fact]
    public void Forget_StrmThatIsNotThisServersLink_IsLeft()
    {
        var root = Path.Combine(_harness.TempDir, "library");
        var path = Path.Combine(root, "Film (2020)", "Film (2020).strm");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "http://example.com/stream.mkv");
        _harness.Content.Upsert(ContentRow(Gone, "link-1", path, StorageMode.Link));
        _harness.LibraryStub.Answer("GetVirtualFolders", _ => new List<VirtualFolderInfo> { new() { Locations = new[] { root } } });

        Rows().Forget(Gone, Other);

        Assert.True(File.Exists(path));
    }

    private static SyncItem ContentRow(string serverKey, string id, string localPath, StorageMode mode) => new()
    {
        SourceLibraryId = "lib",
        LocalLibraryId = "local",
        SourceItemId = id,
        SourcePath = "/src/" + id + ".mkv",
        SourceSize = 1,
        SourceCreateDate = DateTime.UtcNow,
        LocalPath = localPath,
        Status = SyncStatus.Synced,
        StatusDate = DateTime.UtcNow,
        ServerKey = serverKey,
        StorageMode = mode
    };

    private static string WriteLink(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "http://127.0.0.1:8096/Zooid/Link/link-1?k=secret");
        return path;
    }

    private void Seed(string serverKey)
    {
        _harness.Content.Upsert(ContentRow(serverKey, "item-" + serverKey, "/nowhere/" + serverKey + ".mkv", StorageMode.Copy));
        _harness.Metadata.Upsert(new MetadataSyncItem { SourceLibraryId = "lib-" + serverKey, LocalLibraryId = "local", SourceItemId = "item-" + serverKey, StatusDate = DateTime.UtcNow, ServerKey = serverKey });
        _harness.People.Upsert(new PeopleSyncItem { PersonName = "Person " + serverKey, StatusDate = DateTime.UtcNow, ServerKey = serverKey });
        _harness.Outbound.Enqueue(new OutboundHint { PeerKey = serverKey, Kind = HintKind.Metadata, Key = "obj", ItemId = "obj", VersionServerId = "me", VersionTimestamp = DateTime.UtcNow }, "me");
    }

    private static InboundHint Hint(string origin) => new()
    {
        HintId = origin + ":1",
        OriginServerId = origin,
        Kind = HintKind.Metadata,
        Key = "k",
        VersionServerId = origin,
        VersionTimestamp = DateTime.UtcNow,
        ReceivedAt = DateTime.UtcNow,
        NextAttempt = DateTime.UtcNow
    };

    private ConnectionRows Rows()
        => new(_harness.Content, _harness.Metadata, _harness.People, _harness.Outbound, _harness.Inbound, _harness.Library, NullLogger<ConnectionRows>.Instance);
}
