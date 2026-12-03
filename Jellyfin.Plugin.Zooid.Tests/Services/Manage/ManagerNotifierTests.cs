using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Services.Manage;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Manage;

/// <summary>
/// The notifier must tell the manager it manages this server, tell a replaced manager it does not, and say when the manager did not hear.
/// </summary>
public sealed class ManagerNotifierTests : IDisposable
{
    private const string First = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string Second = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

    private readonly List<(string Host, string Body)> _sent = new();
    private readonly HashSet<string> _down = new();
    private readonly FakeConfigManager _config = new();
    private readonly ManagerNotifier _notifier;

    /// <summary>
    /// Initializes a new instance of the <see cref="ManagerNotifierTests"/> class, with two connections.
    /// </summary>
    public ManagerNotifierTests()
    {
        _config.Configuration.Servers.Add(new SourceServer { Key = "first", Url = "http://first:8096", Identity = new ConnectionIdentity { ServerId = First, Accepted = true } });
        _config.Configuration.Servers.Add(new SourceServer { Key = "second", Url = "http://second:8096", Identity = new ConnectionIdentity { ServerId = Second, Accepted = true } });
        var handler = new StubHandler(request =>
        {
            var host = request.RequestUri!.Host;
            if (_down.Contains(host))
            {
                throw new HttpRequestException("down");
            }

            lock (_sent)
            {
                _sent.Add((host, request.Content!.ReadAsStringAsync().Result));
            }

            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });
        _notifier = new ManagerNotifier(_config, new ControllerClientFactory(handler), NullLogger<ManagerNotifier>.Instance);
    }

    /// <inheritdoc />
    public void Dispose() => _notifier.Dispose();

    /// <summary>
    /// The manager is told, and after a change the old one is told no and the new one yes.
    /// True: each manager knows what it manages.
    /// False: a replaced manager would keep its Manage button, or a new one would never get it.
    /// </summary>
    [Fact]
    public async Task NotifyAsync_TellsTheManagerAndTheReplacedOne()
    {
        _config.Configuration.ManagerServerId = First;
        var heard = await _notifier.NotifyAsync(CancellationToken.None);
        var first = _sent.ToList();
        _sent.Clear();

        _config.Configuration.ManagerServerId = Second;
        await _notifier.NotifyAsync(CancellationToken.None);

        Assert.True(heard);
        Assert.Equal(new[] { ("first", "{\"Manages\":true}") }, first);
        Assert.Equal(new[] { ("first", "{\"Manages\":false}"), ("second", "{\"Manages\":true}") }, _sent);
    }

    /// <summary>
    /// A manager that cannot be reached does not throw and reads as not heard, and a replaced one that was down is told on the next try.
    /// True: the loop tries again soon, so a manager that was down when this server started still learns.
    /// False: a manager down at start would never get its Manage button, or a save would throw.
    /// </summary>
    [Fact]
    public async Task NotifyAsync_ManagerDown_IsToldOnTheNextTry()
    {
        _config.Configuration.ManagerServerId = First;
        await _notifier.NotifyAsync(CancellationToken.None);
        _config.Configuration.ManagerServerId = Second;
        _down.Add("first");
        _down.Add("second");

        var heard = await _notifier.NotifyAsync(CancellationToken.None);
        _sent.Clear();
        _down.Clear();
        var later = await _notifier.NotifyAsync(CancellationToken.None);

        Assert.False(heard);
        Assert.True(later);
        Assert.Equal(new[] { ("first", "{\"Manages\":false}"), ("second", "{\"Manages\":true}") }, _sent);
    }

    /// <summary>
    /// With no manager, nobody is told and the notice counts as heard.
    /// True: a server with no manager makes no calls.
    /// False: the loop would retry every two minutes for a manager that does not exist.
    /// </summary>
    [Fact]
    public async Task NotifyAsync_NoManager_TellsNobody()
    {
        var heard = await _notifier.NotifyAsync(CancellationToken.None);

        Assert.True(heard);
        Assert.Empty(_sent);
    }
}
