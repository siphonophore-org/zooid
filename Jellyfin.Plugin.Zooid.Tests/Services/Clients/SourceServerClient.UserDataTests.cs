using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Jellyfin.Sdk.Generated.Models;
using Microsoft.Kiota.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Clients;

/// <summary>
/// User data reads must return every played item, and must fail loudly when the source cannot answer, so a failure is never read as nothing played.
/// </summary>
public sealed class SourceServerClientUserDataTests
{
    private static readonly Guid User = Guid.Parse("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
    private static readonly Guid Library = Guid.Parse("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb");

    /// <summary>
    /// A batch read asks for the ids with user data, and an empty batch asks for nothing.
    /// True: the check reads the user data of exactly the items it asks for.
    /// False: an empty batch would query the whole library, or the answer would carry no user data.
    /// </summary>
    [Fact]
    public async Task GetItemsWithUserDataByIdsAsync_Ids_AreAskedForWithUserData()
    {
        var id = Guid.NewGuid();
        var server = new ClientStubServer().OnJson("/Items", ClientJson.Page(1, ClientJson.Item(id, path: "/m/a.mkv")));
        using var client = server.Client();

        var none = await client.GetItemsWithUserDataByIdsAsync(User, Array.Empty<Guid?>());
        var result = await client.GetItemsWithUserDataByIdsAsync(User, new Guid?[] { id });

        Assert.Null(none);
        Assert.Equal(id, Assert.Single(result!.Items!).Id);
        var query = Assert.Single(server.Seen).Query;
        Assert.Contains("ids=" + id, query, StringComparison.Ordinal);
        Assert.Contains("enableUserData=true", query, StringComparison.Ordinal);
        Assert.Contains("userId=" + User, query, StringComparison.Ordinal);
    }

    /// <summary>
    /// An error status is rethrown, and a failure without a status returns null.
    /// True: the scan stops before it prunes on an HTTP error, and skips one batch on a network fault.
    /// False: an HTTP error would read as items with no user data.
    /// </summary>
    [Fact]
    public async Task GetItemsWithUserDataByIdsAsync_Failures_ThrowOnStatusAndReturnNullOtherwise()
    {
        var refusing = new ClientStubServer().OnStatus("/Items", HttpStatusCode.InternalServerError);
        var broken = new ClientStubServer().OnThrow("/Items", new HttpRequestException("down"));
        using var refusingClient = refusing.Client();
        using var brokenClient = broken.Client();

        var thrown = await Assert.ThrowsAnyAsync<ApiException>(() => refusingClient.GetItemsWithUserDataByIdsAsync(User, new Guid?[] { Guid.NewGuid() }));
        var missing = await brokenClient.GetItemsWithUserDataByIdsAsync(User, new Guid?[] { Guid.NewGuid() });

        Assert.Equal(500, thrown.ResponseStatusCode);
        Assert.Null(missing);
        await Assert.ThrowsAsync<ArgumentNullException>(() => refusingClient.GetItemsWithUserDataByIdsAsync(User, null!));
    }

    /// <summary>
    /// One page of played items asks for played items of the four media kinds from an index.
    /// True: the watched filter pages through what the user has played.
    /// False: unplayed items or folders would come back as played.
    /// </summary>
    [Fact]
    public async Task GetUserPlayedItemsAsync_Page_AsksForPlayedMedia()
    {
        var server = new ClientStubServer().OnJson("/Items", ClientJson.PageOf(2, 2));
        using var client = server.Client();

        var page = await client.GetUserPlayedItemsAsync(User, Library, startIndex: 40, limit: 20);

        Assert.Equal(2, page!.Items!.Count);
        var query = Assert.Single(server.Seen).Query;
        Assert.Contains("isPlayed=true", query, StringComparison.Ordinal);
        Assert.Contains("includeItemTypes=Movie&includeItemTypes=Episode&includeItemTypes=Audio&includeItemTypes=Video", query, StringComparison.Ordinal);
        Assert.Contains("startIndex=40", query, StringComparison.Ordinal);
        Assert.Contains("limit=20", query, StringComparison.Ordinal);
        Assert.Contains("enableUserData=true", query, StringComparison.Ordinal);
    }

    /// <summary>
    /// An error status on a played page is rethrown, and a failure without a status returns null.
    /// True: the scan stops before it prunes on an HTTP error.
    /// False: an HTTP error would read as a user who played nothing.
    /// </summary>
    [Fact]
    public async Task GetUserPlayedItemsAsync_Failures_ThrowOnStatusAndReturnNullOtherwise()
    {
        using var refusing = new ClientStubServer().OnStatus("/Items", HttpStatusCode.Forbidden).Client();
        using var broken = new ClientStubServer().OnThrow("/Items", new HttpRequestException("down")).Client();

        var thrown = await Assert.ThrowsAnyAsync<ApiException>(() => refusing.GetUserPlayedItemsAsync(User, Library));
        var missing = await broken.GetUserPlayedItemsAsync(User, Library);

        Assert.Equal(403, thrown.ResponseStatusCode);
        Assert.Null(missing);
    }

    /// <summary>
    /// The played id listing returns every played id, and a page that cannot be read fails it.
    /// True: a source that drops the connection stops the scan.
    /// False: the failed page would read as the end, and plays past it would be marked unplayed here.
    /// </summary>
    [Fact]
    public async Task GetUserPlayedItemIdsAsync_PagesThenFailure_ReturnsIdsOrThrows()
    {
        var first = Guid.NewGuid();
        using var answering = new ClientStubServer().OnJson("/Items", ClientJson.Page(1, ClientJson.Item(first))).Client();
        using var broken = new ClientStubServer().OnThrow("/Items", new HttpRequestException("down")).Client();

        var ids = await answering.GetUserPlayedItemIdsAsync(User, Library);
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => broken.GetUserPlayedItemIdsAsync(User, Library));

        Assert.Equal(first, Assert.Single(ids));
        Assert.Contains("at index 0", failure.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A user with nothing played gets an empty set.
    /// True: an empty answer is a valid answer.
    /// False: a user who played nothing would fail every Content scan.
    /// </summary>
    [Fact]
    public async Task GetUserPlayedItemIdsAsync_NothingPlayed_ReturnsEmpty()
    {
        using var client = new ClientStubServer().OnJson("/Items", ClientJson.Page(0)).Client();

        var ids = await client.GetUserPlayedItemIdsAsync(User, Library);

        Assert.Empty(ids);
    }
}
