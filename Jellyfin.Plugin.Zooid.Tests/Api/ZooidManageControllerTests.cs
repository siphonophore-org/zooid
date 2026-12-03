using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.Zooid.Api;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.Manage;
using Jellyfin.Plugin.Zooid.Services.Depots;
using Jellyfin.Plugin.Zooid.Services.Links;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Api;

/// <summary>
/// The manage routes answer and save only for this server's manager, and the notice route records who manages whom.
/// </summary>
public sealed class ZooidManageControllerTests : IDisposable
{
    private readonly ControllerTestHarness _harness = new();
    private readonly SourceServer _peer;
    private readonly User _user = new("remote", "Default", "Default");

    /// <summary>
    /// Initializes a new instance of the <see cref="ZooidManageControllerTests"/> class, with one connection, one library, and one user.
    /// </summary>
    public ZooidManageControllerTests()
    {
        _peer = _harness.AddPeer();
        _harness.LibraryStub.Answer(nameof(ILibraryManager.GetVirtualFolders), _ => new List<VirtualFolderInfo> { new() { ItemId = "11111111111111111111111111111111", Name = "Movies", Locations = new[] { "/m" } } });
        _harness.UserManagerStub.Answer(nameof(IUserManager.GetUsers), _ => new List<User> { _user });
    }

    /// <inheritdoc />
    public void Dispose() => _harness.Dispose();

    private ZooidManageController Controller(string? signedBy = ControllerTestHarness.PeerId, IServiceProvider? services = null)
    {
        var cache = new LinkCache(_harness.Config, Path.Combine(_harness.TempDir, "cache", LinkCache.DefaultFolder), NullLogger<LinkCache>.Instance, () => DateTime.UtcNow);
        var allowance = new PoolAllowance(Path.Combine(_harness.TempDir, PoolAllowance.FileName), _harness.Config, TimeProvider.System, NullLogger<PoolAllowance>.Instance);
        return _harness.Signed(new ZooidManageController(_harness.Config, _harness.Book, _harness.Library, _harness.UserManager, cache, allowance, _harness.Clients, NullLogger<ZooidManageController>.Instance), signedBy, services);
    }

    private static int? Status(IActionResult result) => (result as IStatusCodeActionResult)?.StatusCode;

    /// <summary>
    /// A connection that is not the manager is refused every manage route with 403, and nothing is saved.
    /// True: only the server named under Manager can read or change this server.
    /// False: any connection could change this server's cache or its other connections.
    /// </summary>
    [Fact]
    public void NotTheManager_IsRefused()
    {
        var controller = Controller();

        Assert.Equal(403, Status(controller.Get().Result!));
        Assert.Equal(403, Status(controller.SaveCache(new ManagedCacheSettings())));
        Assert.Equal(403, Status(controller.SaveConnection(_peer.PeerId, new ManagedConnectionEdit())));
        Assert.Equal(0, _harness.Config.Replaces);
    }

    /// <summary>
    /// The manager reads the cache settings, connections, libraries, and users.
    /// True: the manager's sidecar has all it needs to edit this server.
    /// False: the manager would see an empty server, or a library picker with nothing in it.
    /// </summary>
    [Fact]
    public void Manager_ReadsTheServer()
    {
        _harness.Config.Configuration.ManagerServerId = _peer.PeerId;
        _harness.Config.Configuration.PoolSharePercent = 40;

        var managed = Controller().Get().Value!;

        Assert.Equal(_peer.PeerId, managed.ManagerServerId);
        Assert.Equal(40, managed.Cache.PoolSharePercent);
        Assert.Equal(_peer.PeerId, Assert.Single(managed.Servers).PeerId);
        Assert.Equal("Movies", Assert.Single(managed.Libraries).Name);
        Assert.Equal(("remote", _user.Id.ToString("N")), (Assert.Single(managed.Users).Name, managed.Users[0].Id));
    }

    /// <summary>
    /// The manager's cache save and connection save replace the settings, as a page save does.
    /// True: the manager's changes take hold there with the same checks a page save runs.
    /// False: the change would be written past the checks, or not at all.
    /// </summary>
    [Fact]
    public void Manager_Saves()
    {
        _harness.Config.Configuration.ManagerServerId = _peer.PeerId;
        var controller = Controller();

        var cache = controller.SaveCache(new ManagedCacheSettings { PoolSharePercent = 150, HoldersPerTitle = 3 });
        var connection = controller.SaveConnection(_peer.PeerId, new ManagedConnectionEdit { Name = "Hub", PlaysAsUserId = _user.Id.ToString("N"), Rank = 1 });
        var missing = controller.SaveConnection("ffffffffffffffffffffffffffffffff", new ManagedConnectionEdit());

        Assert.Equal((204, 204, 404), (Status(cache), Status(connection), Status(missing)));
        Assert.Equal(2, _harness.Config.Replaces);
        Assert.Equal((100, 3), (_harness.Config.Configuration.PoolSharePercent, _harness.Config.Configuration.HoldersPerTitle));
        var peer = _harness.Config.Configuration.Servers.Single();
        Assert.Equal(("Hub", _user.Id.ToString("N")), (peer.Name, peer.PlaysAsUserId));
    }

    /// <summary>
    /// Each save by the manager writes one Activity page entry.
    /// True: the admin of the managed server can see what its manager changed.
    /// False: another server could change this one with nothing on its Activity page.
    /// </summary>
    [Fact]
    public void Manager_Saves_AreOnTheActivityPage()
    {
        _harness.Config.Configuration.ManagerServerId = _peer.PeerId;
        var (activity, activityStub) = InterfaceStub.Create<MediaBrowser.Model.Activity.IActivityManager>();
        activityStub.Answer(nameof(MediaBrowser.Model.Activity.IActivityManager.CreateAsync), _ => System.Threading.Tasks.Task.CompletedTask);
        var services = _harness.Services(s => s.AddSingleton(new Siphonophore.Stolon.ActivityLogger(activity, NullLogger<Siphonophore.Stolon.ActivityLogger>.Instance)));
        var controller = Controller(services: services);

        controller.SaveCache(new ManagedCacheSettings());
        controller.SaveConnection(_peer.PeerId, new ManagedConnectionEdit { Rank = 1 });

        var entries = activityStub.Calls.Where(c => c.Name == nameof(MediaBrowser.Model.Activity.IActivityManager.CreateAsync)).ToList();
        Assert.Equal(2, entries.Count);
    }

    /// <summary>
    /// A notice records whether the caller names this server as its manager, and an unsigned one is refused.
    /// True: the Connections page here shows Managed on the servers this one manages.
    /// False: a manager would never learn what it manages, or anyone could mark a server as managed.
    /// </summary>
    [Fact]
    public void Notice_MarksTheCaller()
    {
        var on = Controller().Notice(new ManageNotice { Manages = true });
        var managed = _harness.Config.Configuration.Servers.Single().ManagedHere;
        var unsigned = Controller(signedBy: null).Notice(new ManageNotice { Manages = false });

        Assert.Equal((204, 403), (Status(on), Status(unsigned)));
        Assert.True(managed);
        Assert.True(_harness.Config.Configuration.Servers.Single().ManagedHere);
    }
}
