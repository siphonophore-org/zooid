using System;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.Manage;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Clients;

/// <summary>
/// The manage calls must read what a managed server shows, tell a refusal from a failure, and send each save to its route.
/// </summary>
public sealed class SourceServerClientManageTests
{
    /// <summary>
    /// Reading a managed server gives what it shows, null when it answers that it is not managed here, and throws on any other refusal or failure.
    /// True: the page tells "not your server" from an address lock or a server that is down.
    /// False: an address lock refusal would clear the Managed badge, or a server that stopped naming this one as manager would read as down.
    /// </summary>
    /// <param name="status">What the managed server answers.</param>
    /// <param name="notManager">Whether the answer says this server is not its manager.</param>
    /// <param name="outcome">What the call gives: shown, null, or throws.</param>
    [Theory]
    [InlineData(200, false, "shown")]
    [InlineData(403, true, "null")]
    [InlineData(403, false, "throws")]
    [InlineData(500, false, "throws")]
    public async Task GetManagedAsync_TellsTheAnswersApart(int status, bool notManager, string outcome)
    {
        var body = notManager ? System.Text.Json.JsonSerializer.Serialize(Jellyfin.Plugin.Zooid.Utilities.ReasonText.Of("ManageNotManager")) : "{\"Name\":\"Depot\",\"Cache\":{\"LinkCacheSizing\":\"Fixed\"}}";
        var server = new ClientStubServer().OnJson("/Zooid/Manage", body, (HttpStatusCode)status);
        using var client = server.Client();

        var failure = await Record.ExceptionAsync(async () =>
        {
            var managed = await client.GetManagedAsync();
            Assert.Equal(outcome == "shown", managed is not null);
            if (managed is not null)
            {
                Assert.Equal("Depot", managed.Name);
                Assert.Equal(Jellyfin.Plugin.Zooid.Models.ContentSync.Configuration.LinkCacheSizing.Fixed, managed.Cache.LinkCacheSizing);
            }
        });

        Assert.Equal(outcome == "throws", failure is HttpRequestException);
    }

    /// <summary>
    /// Each save goes to its route with its body, and a refusal throws with the managed server's reason.
    /// True: the manager's sidecar shows why a save was refused.
    /// False: a refused save would look saved.
    /// </summary>
    [Fact]
    public async Task Saves_GoToTheirRoutes_AndRefusalsThrow()
    {
        var server = new ClientStubServer()
            .OnStatus("/Zooid/Manage/Cache", HttpStatusCode.NoContent)
            .OnStatus("/Zooid/Manage/Connections/abc", HttpStatusCode.NotFound, "No such connection is here.")
            .OnStatus("/Zooid/Manage/Notice", HttpStatusCode.NoContent)
            .OnJson("/Zooid/Manage/Connections/abc/Libraries", "[{\"Id\":\"1\",\"Name\":\"Movies\",\"Locations\":[\"/m\"]}]");
        using var client = server.Client();

        await client.SaveManagedCacheAsync(new ManagedCacheSettings { PoolSharePercent = 30 });
        var refused = await Record.ExceptionAsync(() => client.SaveManagedConnectionAsync("abc", new ManagedConnectionEdit { Name = "Hub" }));
        await client.SendManageNoticeAsync(true);
        var libraries = await client.GetManagedLibrariesAsync("abc");

        Assert.Contains("\"PoolSharePercent\":30", server.To("/Zooid/Manage/Cache")[0].Body, StringComparison.Ordinal);
        Assert.IsAssignableFrom<HttpRequestException>(refused);
        Assert.Contains("\"Name\":\"Hub\"", server.To("/Zooid/Manage/Connections/abc")[0].Body, StringComparison.Ordinal);
        Assert.Contains("\"Manages\":true", server.To("/Zooid/Manage/Notice")[0].Body, StringComparison.Ordinal);
        Assert.Equal("Movies", Assert.Single(libraries).Name);
    }
}
