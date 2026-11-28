using System;
using Jellyfin.Plugin.Zooid.Api;
using Jellyfin.Plugin.Zooid.Models.Connections;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Api;

/// <summary>
/// The Connections page's routes answer every outcome in the same shape, and list what they made.
/// </summary>
public sealed class ConnectionsControllerTests : IDisposable
{
    private readonly ConnectNetwork _network = new();
    private readonly ControllerTestHarness _harness = new();

    /// <inheritdoc />
    public void Dispose()
    {
        _network.Dispose();
        _harness.Dispose();
    }

    /// <summary>
    /// A code this server cannot make answers 200 with the reason in the outcome, as the other routes do.
    /// True: the page reads every route's answer from one shape and shows the reason.
    /// False: the page would get a bare 400 and show a generic error.
    /// </summary>
    [Fact]
    public void MakeCode_NoServerUrl_AnswersReasonInOutcome()
    {
        var node = _network.Add("a");
        node.Config.Configuration.OwnUrls.Clear();

        var result = Controller(node).MakeCode(new NewCodeRequest(null, true));

        var outcome = Assert.IsType<ConnectResult>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(400, outcome.Status);
        Assert.False(string.IsNullOrEmpty(outcome.Message));
    }

    /// <summary>
    /// A code made from the page answers with the code and shows among the open codes until it expires.
    /// True: the page can show the code to copy and list it to withdraw.
    /// False: a made code could not be handed over or withdrawn.
    /// </summary>
    [Fact]
    public void MakeCode_WithServerUrl_ListsTheOpenCodeUntilItExpires()
    {
        var node = _network.Add("a");
        var controller = Controller(node);

        var outcome = Assert.IsType<ConnectResult>(Assert.IsType<OkObjectResult>(controller.MakeCode(new NewCodeRequest(null, false)).Result).Value);
        var overview = Assert.IsType<ConnectionsOverview>(Assert.IsType<OkObjectResult>(controller.Get().Result).Value);

        Assert.Equal(200, outcome.Status);
        Assert.False(string.IsNullOrEmpty(outcome.Message));
        var code = Assert.Single(overview.Codes);
        Assert.False(code.AcceptOnUse);
        Assert.False(code.Used);
        _network.Clock.Advance(TimeSpan.FromDays(30));
        Assert.Empty(Assert.IsType<ConnectionsOverview>(Assert.IsType<OkObjectResult>(controller.Get().Result).Value).Codes);
    }

    /// <summary>
    /// Builds the controller over one simulated server, on the network's clock.
    /// </summary>
    private ConnectionsController Controller(ConnectNode node)
        => new(node.Identity, node.Store, node.Book, node.Joins, node.Introductions, node.Config, node.Keys, _network.Clock, Rows());

    private ConnectionRows Rows()
        => new(_harness.Content, _harness.Metadata, _harness.People, _harness.Outbound, _harness.Inbound, _harness.Library, NullLogger<ConnectionRows>.Instance);
}
