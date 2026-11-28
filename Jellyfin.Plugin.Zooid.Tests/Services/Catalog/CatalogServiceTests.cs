using System;
using System.Collections.Generic;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Services.Catalog;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Library;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Catalog;

/// <summary>
/// The catalog must name the user a connection plays as, from the connection first and the plugin after, and read only what it offers.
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

    /// <summary>
    /// A connection may read an item in a library offered to it, and nothing else.
    /// True: every peer route that uses the rule answers only within the offered libraries.
    /// False: a connection could read items from libraries it was never offered.
    /// </summary>
    /// <param name="offeredLibrary">Whether the item's library is offered to the connection.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReadRule_OnlyOfferedLibraries(bool offeredLibrary)
    {
        var library = Guid.NewGuid();
        var catalog = Catalog(library);
        var server = new SourceServer();
        if (offeredLibrary)
        {
            server.OfferedLibraryIds.Add(library.ToString("N"));
        }

        Assert.Equal(offeredLibrary, catalog.ReadRule(server)(new Movie { Id = Guid.NewGuid() }));
    }

    /// <summary>
    /// A connection whose Plays as user is gone may read nothing, even in an offered library.
    /// True: removing the user an administrator chose shuts the connection out.
    /// False: a deleted user would leave the connection reading as if no user were set.
    /// </summary>
    [Fact]
    public void ReadRule_PlaysAsUserGone_ReadsNothing()
    {
        var library = Guid.NewGuid();
        var server = new SourceServer { PlaysAsUserId = Guid.NewGuid().ToString("N") };
        server.OfferedLibraryIds.Add(library.ToString("N"));

        Assert.False(Catalog(library).ReadRule(server)(new Movie { Id = Guid.NewGuid() }));
    }

    private static CatalogService Catalog(Guid collectionFolder)
    {
        var (library, stub) = InterfaceStub.Create<ILibraryManager>();
        stub.Answer(nameof(ILibraryManager.GetCollectionFolders), _ => new List<Folder> { new() { Id = collectionFolder } });
        var (dtos, _) = InterfaceStub.Create<IDtoService>();
        var (users, _) = InterfaceStub.Create<IUserManager>();
        return new CatalogService(library, dtos, users, new FakeConfigManager());
    }
}
