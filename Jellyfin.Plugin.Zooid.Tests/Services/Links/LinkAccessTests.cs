using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Configuration;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.Peer;
using Jellyfin.Plugin.Zooid.Services.Clients;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Jellyfin.Plugin.Zooid.Services.Links;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Jellyfin.Plugin.Zooid.Utilities;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Links;

/// <summary>
/// Link access must ask a link's server for an opaque viewer, never naming the user, and remember which servers answered.
/// </summary>
public sealed class LinkAccessTests
{
    private static readonly IdentityStore Identity = TestIdentity.Create();
    private static readonly Guid LocalUser = Guid.Parse("11111111111111111111111111111111");
    private static readonly LinkEntry Link = new("/media/Movies/Film.strm", "/media/Movies/Film.mkv", "aaaa", "a", 1000);

    /// <summary>
    /// Link access and its members refuse missing services, servers, and links.
    /// True: the mistake is named where it was made.
    /// False: a null would fail in the middle of a press of play.
    /// </summary>
    [Fact]
    public async Task Members_NullArguments_Throw()
    {
        var config = new FakeConfigManager();
        var factory = new FakeClientFactory();
        var host = Identity;
        var logger = NullLogger<LinkAccess>.Instance;
        var health = new LinkHealth();
        var access = new LinkAccess(config, factory, logger, health);

        Assert.Throws<ArgumentNullException>(() => new LinkAccess(null!, factory, logger, health));
        Assert.Throws<ArgumentNullException>(() => new LinkAccess(config, null!, logger, health));
        Assert.Throws<ArgumentNullException>(() => new LinkAccess(config, factory, null!, health));
        Assert.Throws<ArgumentNullException>(() => new LinkAccess(config, factory, logger, null!));
        Assert.Throws<ArgumentNullException>(() => access.ServerFor(null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => access.ChooseAsync(null!, LocalUser, null, CancellationToken.None));
    }

    /// <summary>
    /// A link's server is its entry here only while that entry is enabled and set up.
    /// True: a link to a server that was disabled or removed is not asked for.
    /// False: a disabled server would still be called on every play.
    /// </summary>
    /// <param name="key">The entry's key.</param>
    /// <param name="enabled">Whether the entry is enabled.</param>
    /// <param name="accepted">Whether the entry's connection is accepted.</param>
    /// <param name="found">Whether the link has a server.</param>
    [Theory]
    [InlineData("a", true, true, true)]
    [InlineData("A", true, true, true)]
    [InlineData("a", false, true, false)]
    [InlineData("a", true, false, false)]
    [InlineData("other", true, true, false)]
    public void ServerFor_NeedsAnEnabledConfiguredEntry(string key, bool enabled, bool accepted, bool found)
    {
        var server = Server(key);
        server.IsEnabled = enabled;
        server.Identity = new Jellyfin.Plugin.Zooid.Models.Configuration.ConnectionIdentity { Accepted = accepted };
        var access = Access(new FakeClientFactory(), new LinkHealth(), server);

        var result = access.ServerFor(Link);

        Assert.Equal(found, result is not null);
    }

    /// <summary>
    /// A play is asked for by the link's id, naming this server by its Zooid ID and the viewer by an opaque ID.
    /// True: the source decides for the right file and counts the viewer without learning who they are.
    /// False: the source would learn a user ID from here, or count the play as a probe.
    /// </summary>
    [Fact]
    public async Task ChooseAsync_UserPlay_AsksForTheOpaqueViewer()
    {
        using var handler = new StubHandler(_ => Json(new LinkStreamCheckResponse { Allowed = true, ItemId = "aaaa", Size = 1000 }));
        var server = Server("a");

        var choice = await Access(new LinkStubClientFactory(handler), new LinkHealth(), server).ChooseAsync(Link, LocalUser, null, CancellationToken.None);

        using var body = JsonDocument.Parse(Assert.Single(handler.Bodies));
        Assert.Equal(new LinkRoute("a", "aaaa"), choice.Route);
        Assert.Null(choice.Refusal);
        Assert.False(body.RootElement.TryGetProperty("ServerId", out _));
        Assert.Equal("aaaa", body.RootElement.GetProperty("ItemId").GetString());
        Assert.False(body.RootElement.GetProperty("Probe").GetBoolean());
        Assert.Equal(LinkViewer.IdFor(server, LocalUser), body.RootElement.GetProperty("ViewerId").GetString());
        Assert.False(body.RootElement.TryGetProperty("UserId", out _));
        Assert.DoesNotContain(LocalUser.ToString("N"), body.RootElement.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A link whose own server is skipped, with no other server holding the file, is refused without asking anyone.
    /// True: a failover with nowhere to go ends at once with a reason.
    /// False: the server that just failed would be asked again, or the play would hang.
    /// </summary>
    [Fact]
    public async Task ChooseAsync_OnlyServerSkipped_RefusesWithoutAsking()
    {
        var factory = new FakeClientFactory();

        var choice = await Access(factory, new LinkHealth(), Server("a")).ChooseAsync(Link, LocalUser, new[] { "A" }, CancellationToken.None);

        Assert.Null(choice.Route);
        Assert.Equal("The server this link streams from failed.", ReasonText.English(choice.Refusal));
        Assert.Equal(0, factory.Requests);
    }

    /// <summary>
    /// A server that cannot be reached is remembered as down, and one that answers, even with a refusal or an error, is not.
    /// True: only a server that did not answer is passed over on the next play.
    /// False: a server that refused one user would be skipped for everyone for a minute.
    /// </summary>
    /// <param name="answer">How the server answers.</param>
    /// <param name="down">Whether it is remembered as down.</param>
    /// <param name="refusal">The refusal the play ends with.</param>
    [Theory]
    [InlineData("unreachable", true, "Server a could not be reached.")]
    [InlineData("refuses", false, "your account is not mapped to a user on the source")]
    [InlineData("error", false, "The source answered 500: No detail")]
    public async Task ChooseAsync_ServerDoesNotAllow_RemembersOnlyAnOutage(string answer, bool down, string refusal)
    {
        using var handler = new StubHandler(_ => answer switch
        {
            "unreachable" => throw new HttpRequestException("connection refused"),
            "refuses" => Json(new LinkStreamCheckResponse { Allowed = false, Reason = "your account is not mapped to a user on the source" }),
            _ => new HttpResponseMessage(HttpStatusCode.InternalServerError)
        });
        var health = new LinkHealth();

        var choice = await Access(new LinkStubClientFactory(handler), health, Server("a")).ChooseAsync(Link, LocalUser, null, CancellationToken.None);

        Assert.Null(choice.Route);
        Assert.Equal(refusal, ReasonText.English(choice.Refusal));
        Assert.Equal(down, health.IsDown("a"));
    }

    /// <summary>
    /// A refusal with no reason is given a plain one.
    /// True: the viewer is always told something.
    /// False: the player would show a refusal with an empty reason.
    /// </summary>
    [Fact]
    public async Task ChooseAsync_RefusalWithoutReason_GetsAPlainOne()
    {
        using var handler = new StubHandler(_ => Json(new LinkStreamCheckResponse { Allowed = false }));

        var choice = await Access(new LinkStubClientFactory(handler), new LinkHealth(), Server("a")).ChooseAsync(Link, LocalUser, null, CancellationToken.None);

        Assert.Equal("The source refused.", ReasonText.English(choice.Refusal));
    }

    /// <summary>
    /// A server allows compatibility mode only after an allowed answer said so, and a refusal leaves its last word.
    /// True: players with no token stream from a source only while its latest allowed answer permits it.
    /// False: a source that never allowed it, or turned it off, would still stream to players with no token.
    /// </summary>
    [Fact]
    public async Task AllowsCompatibility_FollowsTheLastAllowedAnswer()
    {
        var answer = new LinkStreamCheckResponse { Allowed = true, ItemId = "aaaa", Size = 1000, Compatibility = true };
        using var handler = new StubHandler(_ => Json(answer));
        var access = Access(new LinkStubClientFactory(handler), new LinkHealth(), Server("a"));
        Assert.False(access.AllowsCompatibility("a"));

        await access.ChooseAsync(Link, LocalUser, null, CancellationToken.None);
        var allowed = access.AllowsCompatibility("A");
        answer = new LinkStreamCheckResponse { Allowed = false, Compatibility = false };
        await access.ChooseAsync(Link, LocalUser, null, CancellationToken.None);
        var afterRefusal = access.AllowsCompatibility("a");
        answer = new LinkStreamCheckResponse { Allowed = true, ItemId = "aaaa", Size = 1000 };
        await access.ChooseAsync(Link, LocalUser, null, CancellationToken.None);

        Assert.Equal((true, true, false), (allowed, afterRefusal, access.AllowsCompatibility("a")));
    }

    /// <summary>
    /// A download is asked for with the download flag, and is allowed only when the source says it checked the download.
    /// True: a source that ignores the flag cannot let a user download.
    /// False: a user barred from downloading on the source could download through a link.
    /// </summary>
    /// <param name="checkedHere">Whether the source answers that it checked the download.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChooseForDownloadAsync_NeedsTheSourceToCheckTheDownload(bool checkedHere)
    {
        using var handler = new StubHandler(_ => Json(new LinkStreamCheckResponse { Allowed = true, ItemId = "aaaa", Size = 1000, DownloadAllowed = checkedHere }));

        var choice = await Access(new LinkStubClientFactory(handler), new LinkHealth(), Server("a")).ChooseForDownloadAsync(Link, LocalUser, null, CancellationToken.None);

        using var body = JsonDocument.Parse(Assert.Single(handler.Bodies));
        Assert.True(body.RootElement.GetProperty("Download").GetBoolean());
        Assert.Equal(checkedHere ? new LinkRoute("a", "aaaa") : null, choice.Route);
        Assert.Equal(checkedHere ? null : "Server a needs a newer Zooid to allow downloads.", ReasonText.English(choice.Refusal));
    }

    /// <summary>
    /// A play is asked for without the download flag.
    /// True: the source applies only its playback checks to a play.
    /// False: a user who may play but not download would be refused playback.
    /// </summary>
    [Fact]
    public async Task ChooseAsync_Play_IsNotAskedAsADownload()
    {
        using var handler = new StubHandler(_ => Json(new LinkStreamCheckResponse { Allowed = true, ItemId = "aaaa", Size = 1000 }));

        var choice = await Access(new LinkStubClientFactory(handler), new LinkHealth(), Server("a")).ChooseAsync(Link, LocalUser, null, CancellationToken.None);

        using var body = JsonDocument.Parse(Assert.Single(handler.Bodies));
        Assert.False(body.RootElement.GetProperty("Download").GetBoolean());
        Assert.NotNull(choice.Route);
    }

    /// <summary>
    /// A connection that keeps the link's file in its pool cache stands in for a play, and wins when it rates this server higher.
    /// True: plays move to the holders that want them, which spares the source.
    /// False: holders would hold files nobody ever streams from them.
    /// </summary>
    [Fact]
    public async Task ChooseAsync_HolderRatedHigher_StandsIn()
    {
        var (access, _) = await WithHolderAsync(ReaderRating.High);

        var choice = await access.ChooseAsync(Link, LocalUser, null, CancellationToken.None);

        Assert.Equal(new HolderRoute("d", "aaaa", HeldFileId), choice.Route);
    }

    /// <summary>
    /// A holder that rates this server the same as the source loses to the source, and a skipped holder is not used.
    /// True: the link's own server keeps its plays unless a holder asks for them, and a failed holder is not asked again.
    /// False: every play would leave the source for a holder, or a bad holder would be picked again at once.
    /// </summary>
    [Fact]
    public async Task ChooseAsync_HolderEvenOrSkipped_LeavesTheSource()
    {
        var (access, _) = await WithHolderAsync(ReaderRating.Medium);

        Assert.Equal(new LinkRoute("a", "aaaa"), (await access.ChooseAsync(Link, LocalUser, null, CancellationToken.None)).Route);
        var (rated, _) = await WithHolderAsync(ReaderRating.High);
        Assert.Equal(new LinkRoute("a", "aaaa"), (await rated.ChooseAsync(Link, LocalUser, new[] { "d" }, CancellationToken.None)).Route);
    }

    /// <summary>
    /// When the link's own server refuses the play, no holder stands in.
    /// True: every rule the source sets for a viewer holds for a play from a holder too.
    /// False: a viewer the source refuses could still play the file from a holder.
    /// </summary>
    [Fact]
    public async Task ChooseAsync_SourceRefuses_NoHolder()
    {
        var (access, _) = await WithHolderAsync(ReaderRating.High, sourceAllows: false);

        var choice = await access.ChooseAsync(Link, LocalUser, null, CancellationToken.None);

        Assert.IsNotType<HolderRoute>(choice.Route);
    }

    /// <summary>
    /// A download and this server's own probe never use a holder.
    /// True: only the source checks download permission, and the probe reads the source as before.
    /// False: a holder would hand out a download its source would refuse.
    /// </summary>
    [Fact]
    public async Task ChooseAsync_DownloadOrProbe_UsesNoHolder()
    {
        var (access, _) = await WithHolderAsync(ReaderRating.High);

        Assert.Equal(new LinkRoute("a", "aaaa"), (await access.ChooseForDownloadAsync(Link, LocalUser, null, CancellationToken.None)).Route);
        Assert.Equal(new LinkRoute("a", "aaaa"), (await access.ChooseAsync(Link, null, null, CancellationToken.None)).Route);
    }

    private const string HeldFileId = "1000-abc";

    // A source "a" that allows the play, and a holder "d" that keeps the link's file and rates this server as given.
    private static async Task<(LinkAccess Access, StubHandler Handler)> WithHolderAsync(ReaderRating rating, bool sourceAllows = true)
    {
        var handler = new StubHandler(request => request.RequestUri!.Host == "d"
            ? Json(new Jellyfin.Plugin.Zooid.Models.Depots.PoolHoldings { PoolBytes = 1, ReaderRating = rating, Titles = { new Jellyfin.Plugin.Zooid.Models.Depots.HeldTitle { TitleId = "t", Files = { new Jellyfin.Plugin.Zooid.Models.Depots.HeldFile { SourceServerId = "SRC", SourceItemId = "aaaa", FileId = HeldFileId } } } } })
            : Json(new LinkStreamCheckResponse { Allowed = sourceAllows, Reason = sourceAllows ? null : "the user may not play media", ItemId = "aaaa", Size = 1000, DownloadAllowed = true }));
        var source = Server("a");
        source.Identity!.ServerId = "SRC";
        var holder = Server("d");
        holder.Identity!.ServerId = "DEP";
        holder.Mode = ServerMode.Push;
        var factory = new LinkStubClientFactory(handler);
        var access = Access(factory, new LinkHealth(), source, holder);
        var config = new FakeConfigManager(new PluginConfiguration { Servers = { source, holder } });
        var book = new Jellyfin.Plugin.Zooid.Services.Depots.HoldingsBook(config, factory, new Jellyfin.Plugin.Zooid.Services.Depots.VouchCollector(config, factory, TestIdentity.Create(), TimeProvider.System, NullLogger<Jellyfin.Plugin.Zooid.Services.Depots.VouchCollector>.Instance), NullLogger<Jellyfin.Plugin.Zooid.Services.Depots.HoldingsBook>.Instance);
        await book.RefreshAsync(CancellationToken.None);
        access.Holdings = book;
        return (access, handler);
    }

    private static HttpResponseMessage Json(object body)
        => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };

    private static SourceServer Server(string key)
        => new() { Key = key, Name = "Server " + key, Url = "http://" + key + ":8096", Identity = new Jellyfin.Plugin.Zooid.Models.Configuration.ConnectionIdentity { Accepted = true }, Mode = ServerMode.Pull };

    private static LinkAccess Access(ISourceServerClientFactory factory, LinkHealth health, params SourceServer[] servers)
    {
        var config = new PluginConfiguration();
        config.Servers.AddRange(servers);
        return new LinkAccess(new FakeConfigManager(config), factory, NullLogger<LinkAccess>.Instance, health, LinkAccess.Hedge);
    }
}
