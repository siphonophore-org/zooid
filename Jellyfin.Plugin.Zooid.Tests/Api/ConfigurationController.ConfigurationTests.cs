using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Api;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.ContentSync.Configuration;
using Jellyfin.Plugin.Zooid.Services.Clients;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Api;

/// <summary>
/// The setup routes call only a connected server, through its signed catalog routes, and report every failure in words the page can show.
/// </summary>
public sealed class ConfigurationControllerConfigurationTests : IDisposable
{
    private const string Url = "http://127.0.0.1:8096";
    private const string ItemId = "33333333-3333-3333-3333-333333333333";

    private readonly ControllerTestHarness _harness = new();
    private readonly List<string> _queries = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="ConfigurationControllerConfigurationTests"/> class, with a peer that answers as a server with Zooid.
    /// </summary>
    public ConfigurationControllerConfigurationTests()
    {
        _harness.Peer = request =>
        {
            _queries.Add(request.RequestUri!.PathAndQuery);
            return request.RequestUri.AbsolutePath switch
            {
                "/Zooid/Catalog/Libraries" => ControllerTestHarness.Json("[{\"Name\":\"Movies\",\"ItemId\":\"lib-1\",\"Locations\":[\"/media/movies\"]},{\"Name\":null,\"ItemId\":null,\"Locations\":null}]"),
                "/Zooid/Catalog/Items" => ControllerTestHarness.Json("{\"Items\":[{\"Id\":\"" + ItemId + "\",\"Name\":\"Film\",\"ProductionYear\":2020,\"Overview\":\"About\",\"Path\":\"/media/movies/Film\",\"Type\":\"Movie\"}],\"TotalRecordCount\":7,\"StartIndex\":0}"),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            };
        };
    }

    /// <inheritdoc/>
    public void Dispose() => _harness.Dispose();

    /// <summary>
    /// The libraries route needs a saved entry that is connected, and asks nothing of a server that is not.
    /// True: the picker is refused before any call for an unknown or unconnected entry.
    /// False: the route could be used to call a server this one never connected to.
    /// </summary>
    [Theory]
    [InlineData(null, false)]
    [InlineData("unknown", false)]
    [InlineData("peer", true)]
    public async Task GetSourceLibraries_EntryNotConnected_Answers400(string? serverKey, bool addUnconnected)
    {
        if (addUnconnected)
        {
            _harness.AddPeer().Identity = null;
        }

        var result = await _harness.Configuration().GetSourceLibraries(new TestConnectionRequest { ServerKey = serverKey }, CancellationToken.None);

        Assert.Equal("The server is not configured.", Assert.IsType<BadRequestObjectResult>(result.Result).Value);
        Assert.Empty(_harness.Clients.Created);
    }

    /// <summary>
    /// The libraries route reads the connected server's catalog and maps each library's ID, name, and folders, with empty values where the server sent none.
    /// True: the library picker lists what the server offers, and a library with missing fields does not break it.
    /// False: the picker would be empty, or fail on a library without folders.
    /// </summary>
    [Fact]
    public async Task GetSourceLibraries_ServerAnswers_MapsEachLibrary()
    {
        var entry = _harness.AddPeer();

        var result = await _harness.Configuration().GetSourceLibraries(new TestConnectionRequest { ServerKey = entry.Key }, CancellationToken.None);

        var libraries = Assert.IsType<List<LibraryDto>>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(2, libraries.Count);
        Assert.Equal(("lib-1", "Movies"), (libraries[0].Id, libraries[0].Name));
        Assert.Equal(new[] { "/media/movies" }, libraries[0].Locations);
        Assert.Equal((string.Empty, string.Empty), (libraries[1].Id, libraries[1].Name));
        Assert.Empty(libraries[1].Locations);
        Assert.Equal(new[] { "/Zooid/Catalog/Libraries" }, _harness.PeerPaths);
    }

    /// <summary>
    /// A server that fails to list its libraries answers with an empty list.
    /// True: the picker shows nothing to choose.
    /// False: a failing server would break the settings page.
    /// </summary>
    [Fact]
    public async Task GetSourceLibraries_ServerAnswersWithAnError_AnswersAnEmptyList()
    {
        var entry = _harness.AddPeer();
        _harness.Peer = _ => new HttpResponseMessage(HttpStatusCode.InternalServerError);

        var result = await _harness.Configuration().GetSourceLibraries(new TestConnectionRequest { ServerKey = entry.Key }, CancellationToken.None);

        Assert.Empty(Assert.IsType<List<LibraryDto>>(Assert.IsType<OkObjectResult>(result.Result).Value));
    }

    /// <summary>
    /// A refusal from the client factory answers 400 with the factory's reason.
    /// True: the page shows why the entry was refused.
    /// False: the refusal would surface as an unhandled error.
    /// </summary>
    [Fact]
    public async Task GetSourceLibraries_FactoryRefuses_Answers400WithItsReason()
    {
        var entry = _harness.AddPeer();
        _harness.Clients.Refusal = "that address is not allowed";

        var result = await _harness.Configuration().GetSourceLibraries(new TestConnectionRequest { ServerKey = entry.Key }, CancellationToken.None);

        Assert.Equal("that address is not allowed", Assert.IsType<BadRequestObjectResult>(result.Result).Value);
    }

    /// <summary>
    /// Browsing a library is refused with 400 when no library is named, the ID is not one, or the entry is not set up.
    /// True: the picker hears what is wrong and the server is never called.
    /// False: a malformed request would reach the server, or throw.
    /// </summary>
    [Theory]
    [InlineData("", true, "Select a library.")]
    [InlineData("  ", true, "Select a library.")]
    [InlineData(null, true, "Select a library.")]
    [InlineData("not-an-id", true, "The library ID is not valid.")]
    [InlineData(ItemId, false, "The server is not configured.")]
    public async Task GetSourceLibraryItems_BadLibraryOrNoServer_Answers400(string? libraryId, bool configured, string message)
    {
        if (configured)
        {
            _harness.AddPeer();
        }

        var result = await _harness.Configuration().GetSourceLibraryItems(libraryId!);

        Assert.Equal(message, Assert.IsType<BadRequestObjectResult>(result.Result).Value);
        Assert.Empty(_harness.PeerPaths);
    }

    /// <summary>
    /// An entry whose connection was never accepted counts as not set up.
    /// True: the picker is refused before any call.
    /// False: an entry that is not connected would be browsed unsigned.
    /// </summary>
    [Fact]
    public async Task GetSourceLibraryItems_EntryNotConnected_Answers400()
    {
        _harness.AddPeer().Identity!.Accepted = false;

        var result = await _harness.Configuration().GetSourceLibraryItems(ItemId);

        Assert.Equal("The server is not configured.", Assert.IsType<BadRequestObjectResult>(result.Result).Value);
    }

    /// <summary>
    /// A library's items are mapped with the server's total count.
    /// True: the picker shows each item's name, year, path, and type, and pages by the real total.
    /// False: the picker would show blank rows or stop after one page.
    /// </summary>
    [Fact]
    public async Task GetSourceLibraryItems_ServerAnswers_MapsTheItemsAndTheTotal()
    {
        _harness.AddPeer();

        var result = await _harness.Configuration().GetSourceLibraryItems(ItemId);

        var body = Assert.IsType<SourceLibraryItemsResponse>(Assert.IsType<OkObjectResult>(result.Result).Value);
        var item = Assert.Single(body.Items);
        Assert.Equal(7, body.TotalCount);
        Assert.Equal(Guid.Parse(ItemId).ToString("N"), item.Id);
        Assert.Equal(("Film", 2020, "About", "/media/movies/Film", "Movie"), (item.Name, item.Year, item.Overview, item.Path, item.Type));
    }

    /// <summary>
    /// The page size is held between 1 and 200 and the start is never negative, and skip and take win over startIndex and limit.
    /// True: the largest page a caller can ask the source for is 200 items.
    /// False: one request could ask the source for its whole library.
    /// </summary>
    [Theory]
    [InlineData(0, 50, null, null, "\"StartIndex\":0", "\"Limit\":50")]
    [InlineData(-5, 100000, null, null, "\"StartIndex\":0", "\"Limit\":200")]
    [InlineData(10, 0, null, null, "\"StartIndex\":10", "\"Limit\":1")]
    [InlineData(10, 20, 30, 40, "\"StartIndex\":30", "\"Limit\":40")]
    [InlineData(10, 20, -1, int.MaxValue, "\"StartIndex\":0", "\"Limit\":200")]
    [InlineData(10, 20, 5, int.MinValue, "\"StartIndex\":5", "\"Limit\":1")]
    public async Task GetSourceLibraryItems_Paging_IsClamped(int startIndex, int limit, int? skip, int? take, string expectedStart, string expectedLimit)
    {
        _harness.AddPeer();

        await _harness.Configuration().GetSourceLibraryItems(ItemId, startIndex: startIndex, limit: limit, skip: skip, take: take);

        Assert.Equal("/Zooid/Catalog/Items", Assert.Single(_queries));
        var body = Assert.Single(_harness.PeerHandler.Bodies);
        Assert.Contains(expectedStart, body, StringComparison.Ordinal);
        Assert.Contains(expectedLimit, body, StringComparison.Ordinal);
    }

    /// <summary>
    /// Collections and playlists are browsed without a library ID, each asking the source for its own item type.
    /// True: the filter picker lists collections or playlists across the whole server.
    /// False: both would be refused for want of a library.
    /// </summary>
    [Theory]
    [InlineData(true, false, "BoxSet")]
    [InlineData(false, true, "Playlist")]
    public async Task GetSourceLibraryItems_CollectionsOrPlaylists_NeedNoLibrary(bool collections, bool playlists, string itemType)
    {
        _harness.AddPeer();

        var result = await _harness.Configuration().GetSourceLibraryItems(string.Empty, collections: collections, playlists: playlists);

        Assert.IsType<OkObjectResult>(result.Result);
        Assert.Contains("\"IncludeItemTypes\":[\"" + itemType + "\"]", Assert.Single(_harness.PeerHandler.Bodies), StringComparison.Ordinal);
    }

    /// <summary>
    /// A source that answers with an error gives an empty page.
    /// True: the picker shows no items.
    /// False: a failing source would break the picker.
    /// </summary>
    [Fact]
    public async Task GetSourceLibraryItems_ServerAnswersWithAnError_AnswersAnEmptyPage()
    {
        _harness.AddPeer();
        _harness.Peer = _ => new HttpResponseMessage(HttpStatusCode.InternalServerError);

        var result = await _harness.Configuration().GetSourceLibraryItems(ItemId);

        var body = Assert.IsType<SourceLibraryItemsResponse>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Empty(body.Items);
        Assert.Equal(0, body.TotalCount);
    }

    /// <summary>
    /// A refusal from the client factory answers 400 without the factory's reason.
    /// True: the picker hears that the items could not be loaded.
    /// False: the refusal would surface as an unhandled error.
    /// </summary>
    [Fact]
    public async Task GetSourceLibraryItems_FactoryRefuses_Answers400()
    {
        _harness.AddPeer();
        _harness.Clients.Refusal = "that address is not allowed";

        var result = await _harness.Configuration().GetSourceLibraryItems(ItemId);

        Assert.Equal("Could not load the items from the server.", Assert.IsType<BadRequestObjectResult>(result.Result).Value);
    }

    /// <summary>
    /// Each setup route requires elevation and answers one verb at its own path.
    /// True: only an administrator can make this server call another server.
    /// False: any signed in user could probe a connected server through these routes.
    /// </summary>
    [Theory]
    [InlineData(nameof(ConfigurationController.GetSourceLibraries), "POST", "GetSourceLibraries")]
    [InlineData(nameof(ConfigurationController.GetSourceLibraryItems), "GET", "SourceLibraryItems")]
    public void Route_RequiresElevation(string action, string verb, string template)
    {
        ControllerRouteAssert.Elevated(typeof(ConfigurationController), action, verb, template);
    }

    /// <summary>
    /// A server that does not answer in time is a 400 with a reason on both routes, and a request the page dropped is not.
    /// True: the picker says the server did not answer, and closing it logs no failure.
    /// False: a timeout would escape as an unhandled error, or a closed picker would log one.
    /// </summary>
    [Fact]
    public async Task SourceRoutes_Timeout_Answers400_AndADroppedRequestThrows()
    {
        var entry = _harness.AddPeer();
        _harness.Peer = _ => throw new TaskCanceledException("timed out", new TimeoutException());
        using var dropped = new CancellationTokenSource();
        await dropped.CancelAsync();
        var request = new TestConnectionRequest { ServerKey = entry.Key };

        Assert.IsType<BadRequestObjectResult>((await _harness.Configuration().GetSourceLibraries(request, CancellationToken.None)).Result);
        Assert.IsType<BadRequestObjectResult>((await _harness.Configuration().GetSourceLibraryItems(ItemId)).Result);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _harness.Configuration().GetSourceLibraries(request, dropped.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _harness.Configuration().GetSourceLibraryItems(ItemId, cancellationToken: dropped.Token));
    }
}
