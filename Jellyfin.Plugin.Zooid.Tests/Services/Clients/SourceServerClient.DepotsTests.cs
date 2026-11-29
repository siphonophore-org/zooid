using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.Depots;
using Jellyfin.Plugin.Zooid.Services.Clients;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Clients;

/// <summary>
/// The client must read a holder's holdings and tell no pool from a failure, ask plays in batches, and open a pool file for one viewer.
/// </summary>
public sealed class SourceServerClientDepotsTests
{
    /// <summary>
    /// Holdings are read as the holder sent them, and a 404 means it keeps no pool cache.
    /// True: a server with no pool share is simply not a holder.
    /// False: every server without a pool would read as failing.
    /// </summary>
    [Fact]
    public async Task GetHoldingsAsync_ReadsOrReturnsNullFor404()
    {
        var server = new ClientStubServer().OnJson(SourceServerClient.HoldingsPath, "{\"PoolBytes\":7,\"ReaderRating\":\"Low\",\"Titles\":[{\"TitleId\":\"t\",\"Files\":[{\"SourceServerId\":\"s\",\"SourceItemId\":\"i\",\"FileId\":\"1-a\"}]}]}");
        using var client = server.Client();

        var holdings = await client.GetHoldingsAsync();

        Assert.Equal((7L, ReaderRating.Low, "1-a"), (holdings!.PoolBytes, holdings.ReaderRating, holdings.Titles[0].Files[0].FileId));
        using var none = new ClientStubServer().OnStatus(SourceServerClient.HoldingsPath, HttpStatusCode.NotFound).Client();
        Assert.Null(await none.GetHoldingsAsync());
    }

    /// <summary>
    /// Holdings are asked with a POST whose body carries each vouch once, with empty ones dropped and no more than the holder reads.
    /// True: a holder gets every vouch it can check, and a long list never makes the request refused.
    /// False: a holder would see no vouches and leave out every source's titles, or refuse an oversized request.
    /// </summary>
    [Fact]
    public async Task GetHoldingsAsync_PostsTheVouches()
    {
        var server = new ClientStubServer().OnJson(SourceServerClient.HoldingsPath, "{\"PoolBytes\":1}");
        using var client = server.Client();
        var vouches = Enumerable.Range(0, Jellyfin.Plugin.Zooid.Api.ZooidDepotController.MaxSources + 5).Select(i => new HoldingsVouch { ServerId = "S" + i, Vouch = "v" + i })
            .Prepend(new HoldingsVouch { ServerId = "S0", Vouch = "again" })
            .Prepend(new HoldingsVouch { ServerId = "EMPTY", Vouch = string.Empty })
            .ToList();

        await client.GetHoldingsAsync(vouches);

        var seen = Assert.Single(server.To(SourceServerClient.HoldingsPath));
        var sent = System.Text.Json.JsonSerializer.Deserialize<HoldingsRequest>(seen.Body)!;
        Assert.Equal(HttpMethod.Post, seen.Method);
        Assert.Equal(string.Empty, seen.Query);
        Assert.Equal(Jellyfin.Plugin.Zooid.Api.ZooidDepotController.MaxSources, sent.Vouches.Count);
        Assert.Equal(("S0", "again"), (sent.Vouches[0].ServerId, sent.Vouches[0].Vouch));
        Assert.DoesNotContain(sent.Vouches, v => v.ServerId == "EMPTY");
    }

    /// <summary>
    /// Any other refusal throws with its status, so a holder that is down keeps its last holdings.
    /// True: a brief outage does not make a holder vanish.
    /// False: a 503 would read as a pool that holds nothing.
    /// </summary>
    [Fact]
    public async Task GetHoldingsAsync_Refused_Throws()
    {
        using var client = new ClientStubServer().OnStatus(SourceServerClient.HoldingsPath, HttpStatusCode.ServiceUnavailable).Client();

        var thrown = await Assert.ThrowsAnyAsync<HttpRequestException>(() => client.GetHoldingsAsync());

        Assert.Equal(HttpStatusCode.ServiceUnavailable, thrown.StatusCode);
    }

    /// <summary>
    /// Plays are asked in batches no larger than a request may name, each item once, and the answers are joined.
    /// True: a large library's plays are read without a refused request.
    /// False: a library past the batch size would get no plays at all.
    /// </summary>
    [Fact]
    public async Task GetPlaysAsync_AsksInBatches()
    {
        var server = new ClientStubServer().On(SourceServerClient.PlaysPath, seen =>
        {
            var asked = System.Text.Json.JsonSerializer.Deserialize<PlaysRequest>(seen.Body)!;
            return ClientStubServer.Json(System.Text.Json.JsonSerializer.Serialize(new PlaysAnswer { Plays = asked.ItemIds.ToDictionary(id => id, _ => 1) }));
        });
        using var client = server.Client();
        var ids = Enumerable.Range(0, PlaysRequest.MaxItems + 5).Select(i => "item" + i).ToList();

        var plays = await client.GetPlaysAsync(ids.Append("ITEM0").ToList());

        Assert.Equal(2, server.To(SourceServerClient.PlaysPath).Count);
        Assert.Equal(ids.Count, plays.Count);
    }

    /// <summary>
    /// A refused plays request throws, so the caller counts that source as unwatched rather than guessing.
    /// True: a source on an older build simply adds no plays.
    /// False: a refusal would read as no plays without a word in the log.
    /// </summary>
    [Fact]
    public async Task GetPlaysAsync_Refused_Throws()
    {
        using var client = new ClientStubServer().OnStatus(SourceServerClient.PlaysPath, HttpStatusCode.NotFound).Client();

        await Assert.ThrowsAnyAsync<HttpRequestException>(() => client.GetPlaysAsync(new[] { "a" }));
    }

    /// <summary>
    /// A pool file is opened by its File ID, with the source's permit, for one viewer, with the range asked for and no retry.
    /// True: the holder counts the read against the right viewer and serves the right bytes.
    /// False: a holder could not apply its stream limits, or a retry would replay a stream.
    /// </summary>
    [Fact]
    public async Task OpenPoolFileAsync_SendsViewerAndRange()
    {
        var server = new ClientStubServer().OnStatus(SourceServerClient.PoolFilePath + "5-abc", HttpStatusCode.PartialContent, "x");
        using var client = server.Client();

        using var answer = await client.OpenPoolFileAsync("5-abc", "123.p_1-x", "viewer1", "bytes=0-9", head: false);

        var seen = Assert.Single(server.To(SourceServerClient.PoolFilePath + "5-abc"));
        Assert.Equal(HttpStatusCode.PartialContent, answer.StatusCode);
        Assert.Equal("?permit=123.p_1-x&viewerId=viewer1", seen.Query);
        Assert.Equal("bytes=0-9", seen.Header("Range"));
        Assert.True(seen.NoRetry);
    }
}
