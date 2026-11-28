using System;
using System.Collections.Generic;
using Jellyfin.Plugin.Zooid.Models.Catalog;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Services.Catalog;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Querying;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Catalog;

/// <summary>
/// The catalog must name the user a connection plays as, from the connection first and the plugin after, and read only the libraries it offers.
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
    /// A read with no parent is held to the offered libraries by their folders on disk, which is how Jellyfin stores an item's top parent.
    /// True: a read by IDs or by date finds the items of an offered library.
    /// False: every read without a parent answers nothing, so no metadata, people, or changes reach the other server.
    /// </summary>
    [Fact]
    public void Items_NoParent_LimitsToOfferedFolders()
    {
        var library = Guid.NewGuid();
        var onDisk = Guid.NewGuid();
        var (manager, stub) = InterfaceStub.Create<ILibraryManager>();
        InternalItemsQuery? asked = null;
        stub.Answer(nameof(ILibraryManager.GetItemById), args => args[0] is Guid id && id == library ? new CollectionFolder { Id = library, PhysicalFolderIds = new[] { onDisk } } : null);
        stub.Answer(nameof(ILibraryManager.GetItemsResult), args =>
        {
            asked = (InternalItemsQuery)args[0]!;
            return new QueryResult<BaseItem>(0, 0, new List<BaseItem>());
        });
        var (dtos, _) = InterfaceStub.Create<IDtoService>();
        var (users, _) = InterfaceStub.Create<IUserManager>();
        var catalog = new CatalogService(manager, dtos, users, new FakeConfigManager());
        var query = new CatalogQuery();
        query.Ids.Add(Guid.NewGuid());

        catalog.Items(new SourceServer { OfferedLibraryIds = new List<string> { library.ToString("N") } }, query);

        Assert.NotNull(asked);
        Assert.Equal(new[] { onDisk }, asked!.TopParentIds);
    }
}
