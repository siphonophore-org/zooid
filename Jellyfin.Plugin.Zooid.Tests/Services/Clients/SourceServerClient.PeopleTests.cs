using System;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Services.Clients;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Clients;

/// <summary>
/// The People read must return every person or fail, since a partial list would prune rows for people it never saw.
/// </summary>
public sealed class SourceServerClientPeopleTests
{
    /// <summary>
    /// Every person the source lists is returned from the paged list, which asks for Person items and the compared fields in a fixed order.
    /// True: the People scan compares overview, ids, tags, lock state, and images.
    /// False: fields left out of the request would read as blank and overwrite local values.
    /// </summary>
    [Fact]
    public async Task GetAllPersonsAsync_Answer_ReturnsEveryPerson()
    {
        var server = new ClientStubServer().OnJson(
            "/Zooid/Catalog/Items",
            ClientJson.Page(2, ClientJson.Item(Guid.NewGuid(), "Person", name: "Ada"), ClientJson.Item(Guid.NewGuid(), "Person", name: "Grace")));
        using var client = server.Client();

        var people = await client.GetAllPersonsAsync();

        Assert.Equal(new[] { "Ada", "Grace" }, people.Select(p => p.Name));
        var sent = Assert.Single(server.Seen).Catalog();
        Assert.Equal(new[] { "Person" }, sent.IncludeItemTypes);
        Assert.True(sent.Recursive);
        Assert.Equal(new[] { "SortName", "DateCreated" }, sent.SortBy);
        Assert.Equal((0, SourceServerClient.PersonPageSize), (sent.StartIndex, sent.Limit));
        Assert.Equal(new[] { "Overview", "ProviderIds", "Tags", "OriginalTitle", "SortName", "DateCreated", "ProductionLocations", "Settings" }, sent.Fields);
        Assert.True(sent.EnableImages);
    }

    /// <summary>
    /// A catalog larger than one page is read page by page until the total.
    /// True: no one request carries a large source's whole catalog.
    /// False: only the first page of people would be listed, and the scan would prune the rest.
    /// </summary>
    [Fact]
    public async Task GetAllPersonsAsync_CatalogLargerThanAPage_ReadsEveryPage()
    {
        var total = SourceServerClient.PersonPageSize + 3;
        var server = Paged(total, index => Person("Person " + index.ToString(CultureInfo.InvariantCulture)));
        using var client = server.Client();

        var people = await client.GetAllPersonsAsync();

        Assert.Equal(total, people.Count);
        Assert.Equal(total, people.Select(p => p.Name).Distinct().Count());
        Assert.Equal(2, server.To("/Zooid/Catalog/Items").Count);
    }

    /// <summary>
    /// A name the source holds under two people keeps the one the source's lookup by name answers with.
    /// True: the scan reads the same person the source itself uses for that name.
    /// False: the scan could take the other person's bio and picture for that name.
    /// </summary>
    [Fact]
    public async Task GetAllPersonsAsync_NameHeldTwice_KeepsTheOneTheSourceUses()
    {
        var unused = Guid.NewGuid();
        var used = Guid.NewGuid();
        var server = new ClientStubServer().On("/Zooid/Catalog/Items", request => ClientStubServer.Json(request.Catalog().PersonName == "Ada"
            ? ClientJson.Page(1, ClientJson.Item(used, "Person", name: "Ada"))
            : ClientJson.Page(3, ClientJson.Item(unused, "Person", name: "Ada"), ClientJson.Item(used, "Person", name: "Ada"), Person("Grace"))));
        using var client = server.Client();

        var people = await client.GetAllPersonsAsync();

        Assert.Equal(new Guid?[] { used }, people.Where(p => p.Name == "Ada").Select(p => p.Id));
        Assert.Equal(2, people.Count);
        Assert.Single(server.Seen, r => r.Catalog().PersonName == "Ada");
    }

    /// <summary>
    /// A doubled name the source's lookup does not know keeps the first person listed.
    /// True: the name is still offered once.
    /// False: the name would be offered twice, or a lookup that finds no one would fail the scan.
    /// </summary>
    [Fact]
    public async Task GetAllPersonsAsync_NameHeldTwiceAndLookupFindsNoOne_KeepsTheFirst()
    {
        var first = Guid.NewGuid();
        var server = new ClientStubServer().On("/Zooid/Catalog/Items", request => ClientStubServer.Json(request.Catalog().PersonName is null
            ? ClientJson.Page(2, ClientJson.Item(first, "Person", name: "Ada"), Person("Ada"))
            : ClientJson.Page(0)));
        using var client = server.Client();

        var people = await client.GetAllPersonsAsync();

        Assert.Equal(first, Assert.Single(people).Id);
    }

    /// <summary>
    /// A lookup that fails for a doubled name fails the read.
    /// True: the scan stops and keeps its rows.
    /// False: a source that went down partway would decide which person a name means.
    /// </summary>
    [Fact]
    public async Task GetAllPersonsAsync_LookupFails_Rethrows()
    {
        var server = new ClientStubServer().On("/Zooid/Catalog/Items", request => request.Catalog().PersonName is null
            ? ClientStubServer.Json(ClientJson.Page(2, Person("Ada"), Person("Ada")))
            : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        using var client = server.Client();

        var refused = await Assert.ThrowsAnyAsync<HttpRequestException>(() => client.GetAllPersonsAsync());

        Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
    }

    /// <summary>
    /// A list that moves while it is read fails the read, whether a person comes twice or the count ends short of the total.
    /// True: the scan stops and keeps its rows.
    /// False: a person skipped between two pages would be pruned.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetAllPersonsAsync_ListMovesWhileRead_Throws(bool repeats)
    {
        var again = ClientJson.Item(Guid.NewGuid(), "Person", name: "Ada");
        var total = SourceServerClient.PersonPageSize + (repeats ? 1 : 5);
        var server = Paged(total, index => repeats && (index == 0 || index == SourceServerClient.PersonPageSize) ? again : Person("Person " + index.ToString(CultureInfo.InvariantCulture)), held: SourceServerClient.PersonPageSize + 1);
        using var client = server.Client();

        var failure = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => client.GetAllPersonsAsync());

        Assert.Contains("changed while it was read", failure.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A source with no people answers an empty list, which is not a failure.
    /// True: an empty catalog is read as empty.
    /// False: a source with no people would fail every People scan.
    /// </summary>
    [Fact]
    public async Task GetAllPersonsAsync_EmptyCatalog_ReturnsEmpty()
    {
        using var client = new ClientStubServer().OnJson("/Zooid/Catalog/Items", ClientJson.Page(0)).Client();

        var people = await client.GetAllPersonsAsync();

        Assert.Empty(people);
    }

    /// <summary>
    /// An answer with no list fails the read.
    /// True: the scan stops and keeps its rows.
    /// False: a missing answer would read as no people and prune every row.
    /// </summary>
    [Theory]
    [InlineData("{}")]
    [InlineData("{\"TotalRecordCount\":5}")]
    public async Task GetAllPersonsAsync_AnswerWithoutAList_Throws(string body)
    {
        var server = new ClientStubServer().OnJson("/Zooid/Catalog/Items", body);
        using var client = server.Client();

        var failure = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => client.GetAllPersonsAsync());

        Assert.Contains("no answer", failure.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// An error status and a broken connection both throw what went wrong.
    /// True: the scan stops before it prunes.
    /// False: a source that is down would look like one with no people.
    /// </summary>
    [Fact]
    public async Task GetAllPersonsAsync_SourceFails_Rethrows()
    {
        var refusingServer = new ClientStubServer().OnStatus("/Zooid/Catalog/Items", HttpStatusCode.ServiceUnavailable);
        using var refusing = refusingServer.Client();
        using var broken = new ClientStubServer().OnThrow("/Zooid/Catalog/Items", new HttpRequestException("down")).Client();

        var refused = await Assert.ThrowsAnyAsync<HttpRequestException>(() => refusing.GetAllPersonsAsync());
        var down = await Assert.ThrowsAnyAsync<HttpRequestException>(() => broken.GetAllPersonsAsync());

        Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
        Assert.Equal("down", down.Message);
        Assert.Single(refusingServer.Seen);
    }

    /// <summary>
    /// A cancelled read throws the cancellation.
    /// True: a stopped task ends the read.
    /// False: a cancelled read would be logged and handled as a failed source.
    /// </summary>
    [Fact]
    public async Task GetAllPersonsAsync_Cancelled_Throws()
    {
        using var client = new ClientStubServer().Client();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetAllPersonsAsync(cancelled.Token));
    }

    private static string Person(string name) => ClientJson.Item(Guid.NewGuid(), "Person", name: name);

    /// <summary>
    /// Builds a source that answers the paged list from the start index and limit it is asked for.
    /// </summary>
    /// <param name="total">The total every page reports.</param>
    /// <param name="person">Writes the person at an index.</param>
    /// <param name="held">How many people the source really holds, or null for the total.</param>
    private static ClientStubServer Paged(int total, Func<int, string> person, int? held = null)
        => new ClientStubServer().On("/Zooid/Catalog/Items", request =>
        {
            var start = request.Catalog().StartIndex;
            var limit = request.Catalog().Limit;
            var count = Math.Max(0, Math.Min(limit, (held ?? total) - start));
            return ClientStubServer.Json(ClientJson.Page(total, Enumerable.Range(start, count).Select(person).ToArray()));
        });
}
