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
        var access = new LinkAccess(config, factory, host, logger, health);

        Assert.Throws<ArgumentNullException>(() => new LinkAccess(null!, factory, host, logger, health));
        Assert.Throws<ArgumentNullException>(() => new LinkAccess(config, null!, host, logger, health));
        Assert.Throws<ArgumentNullException>(() => new LinkAccess(config, factory, null!, logger, health));
        Assert.Throws<ArgumentNullException>(() => new LinkAccess(config, factory, host, null!, health));
        Assert.Throws<ArgumentNullException>(() => new LinkAccess(config, factory, host, logger, null!));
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
    /// <param name="apiKey">Any text when the entry's identity is accepted, empty when not.</param>
    /// <param name="found">Whether the link has a server.</param>
    [Theory]
    [InlineData("a", true, "k", true)]
    [InlineData("A", true, "k", true)]
    [InlineData("a", false, "k", false)]
    [InlineData("a", true, "", false)]
    [InlineData("other", true, "k", false)]
    public void ServerFor_NeedsAnEnabledConfiguredEntry(string key, bool enabled, string apiKey, bool found)
    {
        var server = Server(key);
        server.IsEnabled = enabled;
        server.Identity = new Jellyfin.Plugin.Zooid.Models.Configuration.ConnectionIdentity { Accepted = !string.IsNullOrWhiteSpace(apiKey) };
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
        Assert.Equal(Identity.ServerId(), body.RootElement.GetProperty("ServerId").GetString());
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
        Assert.Equal("the server this link streams from failed", choice.Refusal);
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
    [InlineData("unreachable", true, "Server a could not be reached")]
    [InlineData("refuses", false, "your account is not mapped to a user on the source")]
    [InlineData("error", false, "the source answered 500: ")]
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
        Assert.Equal(refusal, choice.Refusal);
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

        Assert.Equal("the source refused", choice.Refusal);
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
        Assert.Equal(checkedHere ? null : "Server a needs a newer Zooid to allow downloads", choice.Refusal);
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

    private static HttpResponseMessage Json(object body)
        => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };

    private static SourceServer Server(string key)
        => new() { Key = key, Name = "Server " + key, Url = "http://" + key + ":8096", Identity = new Jellyfin.Plugin.Zooid.Models.Configuration.ConnectionIdentity { Accepted = true }, Mode = ServerMode.Pull };

    private static LinkAccess Access(ISourceServerClientFactory factory, LinkHealth health, params SourceServer[] servers)
    {
        var config = new PluginConfiguration();
        config.Servers.AddRange(servers);
        return new LinkAccess(new FakeConfigManager(config), factory, Identity, NullLogger<LinkAccess>.Instance, health, LinkAccess.Hedge);
    }
}
