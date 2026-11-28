using System;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Services.Catalog;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Library;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Catalog;

/// <summary>
/// The catalog must name the user a connection plays as, from the connection first and the plugin after.
/// </summary>
public sealed class CatalogServiceTests
{
    /// <summary>
    /// The connection's Plays as wins, the plugin's stands in, and nothing set or an unreadable ID is none.
    /// True: every link and catalog read runs as the user the administrator chose.
    /// False: a connection would play as nobody when the plugin sets a user, or as a user no one chose.
    /// </summary>
    /// <param name="own">The connection's Plays as.</param>
    /// <param name="plugin">The plugin's Plays as.</param>
    /// <param name="expected">The user played as, or null.</param>
    [Theory]
    [InlineData("11111111111111111111111111111111", "22222222222222222222222222222222", "11111111111111111111111111111111")]
    [InlineData("", "22222222222222222222222222222222", "22222222222222222222222222222222")]
    [InlineData("", "", null)]
    [InlineData("not-an-id", "22222222222222222222222222222222", null)]
    [InlineData("00000000000000000000000000000000", "", null)]
    public void PlaysAsId_ConnectionThenPlugin(string own, string plugin, string? expected)
    {
        var config = new FakeConfigManager();
        config.Configuration.PlaysAsUserId = plugin;
        var (library, _) = InterfaceStub.Create<ILibraryManager>();
        var (dtos, _) = InterfaceStub.Create<IDtoService>();
        var (users, _) = InterfaceStub.Create<IUserManager>();
        var catalog = new CatalogService(library, dtos, users, config);

        var id = catalog.PlaysAsId(new SourceServer { PlaysAsUserId = own });

        Assert.Equal(expected is null ? null : Guid.Parse(expected), id);
    }
}
