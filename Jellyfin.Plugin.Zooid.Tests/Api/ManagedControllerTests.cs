using System;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Api;
using Jellyfin.Plugin.Zooid.Models.Manage;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Api;

/// <summary>
/// The managed routes must ask the managed server, answer what it said, and keep its row's Managed badge true to its last answer.
/// </summary>
public sealed class ManagedControllerTests : IDisposable
{
    private readonly ControllerTestHarness _harness = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="ManagedControllerTests"/> class, with one connection.
    /// </summary>
    public ManagedControllerTests() => _harness.AddPeer();

    /// <inheritdoc />
    public void Dispose() => _harness.Dispose();

    private ManagedController Controller()
        => ControllerTestHarness.WithContext(new ManagedController(_harness.Config, _harness.Book, _harness.Clients, NullLogger<ManagedController>.Instance));

    private static int? Status(object? result) => (result as IStatusCodeActionResult)?.StatusCode;

    /// <summary>
    /// A managed server's answer passes through and marks it as managed here, and its 403 clears the mark.
    /// True: the Managed badge follows what the server last said.
    /// False: a server that stopped naming this one as manager would keep its badge and a Manage button that fails.
    /// </summary>
    [Fact]
    public async Task Get_PassesTheAnswer_AndMarksTheRow()
    {
        _harness.Peer = _ => ControllerTestHarness.Json("{\"Name\":\"Depot\"}");
        var shown = await Controller().Get(ControllerTestHarness.PeerId, CancellationToken.None);
        var marked = _harness.Config.Configuration.Servers.Single().ManagedHere;
        _harness.Peer = _ => ControllerTestHarness.Json(System.Text.Json.JsonSerializer.Serialize(Jellyfin.Plugin.Zooid.Utilities.ReasonText.Of("ManageNotManager")), HttpStatusCode.Forbidden);

        var refused = await Controller().Get(ControllerTestHarness.PeerId, CancellationToken.None);

        Assert.Equal("Depot", shown.Value!.Name);
        Assert.True(marked);
        Assert.Equal(403, Status(refused.Result));
        Assert.False(_harness.Config.Configuration.Servers.Single().ManagedHere);
    }

    /// <summary>
    /// A connection that is not here is 404, and a managed server that fails or refuses a save is 502.
    /// True: the sidecar says why a save did not take.
    /// False: a failed save would look saved, or throw into the page.
    /// </summary>
    [Fact]
    public async Task Failures_AreAnswered()
    {
        _harness.Peer = _ => new System.Net.Http.HttpResponseMessage(HttpStatusCode.InternalServerError);

        var missing = await Controller().Get("ffffffffffffffffffffffffffffffff", CancellationToken.None);
        var failed = await Controller().SaveCache(ControllerTestHarness.PeerId, new ManagedCacheSettings(), CancellationToken.None);
        var refused = await Controller().SaveConnection(ControllerTestHarness.PeerId, "abc", new ManagedConnectionEdit(), CancellationToken.None);
        var libraries = await Controller().ConnectionLibraries(ControllerTestHarness.PeerId, "abc", CancellationToken.None);

        Assert.Equal((404, 502, 502, 502), (Status(missing.Result), Status(failed), Status(refused), Status(libraries.Result)));
    }

    /// <summary>
    /// A save the managed server takes is 204, sent to its manage route.
    /// True: the manager's save reaches the managed server.
    /// False: the save would go nowhere or to the wrong route.
    /// </summary>
    [Fact]
    public async Task Save_ReachesTheManagedServer()
    {
        _harness.Peer = _ => new System.Net.Http.HttpResponseMessage(HttpStatusCode.NoContent);

        var saved = await Controller().SaveConnection(ControllerTestHarness.PeerId, "abc", new ManagedConnectionEdit(), CancellationToken.None);

        Assert.Equal(204, Status(saved));
        Assert.Contains("/Zooid/Manage/Connections/abc", _harness.PeerPaths);
    }

    /// <summary>
    /// A managed server that does not answer in time is 502, and a request the page dropped is not answered as a failure.
    /// True: the page hears of a slow server, and closing it writes no warning about a server that is fine.
    /// False: a timeout would throw into the page, or every closed page would log an unreachable server.
    /// </summary>
    [Fact]
    public async Task Timeout_IsAnswered_AndADroppedRequestIsNot()
    {
        _harness.Peer = _ => throw new TaskCanceledException("timed out", new System.TimeoutException());
        using var dropped = new CancellationTokenSource();
        await dropped.CancelAsync();

        var slow = await Controller().Get(ControllerTestHarness.PeerId, CancellationToken.None);

        Assert.Equal(502, Status(slow.Result));
        await Assert.ThrowsAnyAsync<System.OperationCanceledException>(() => Controller().Get(ControllerTestHarness.PeerId, dropped.Token));
    }
}
