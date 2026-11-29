using System;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Connections;

/// <summary>
/// The connection book keeps one entry per accepted server, takes only clean details from the other side, and cuts cleanly.
/// </summary>
public sealed class ConnectionBookTests : IDisposable
{
    private readonly ConnectNetwork _network = new();

    /// <inheritdoc />
    public void Dispose() => _network.Dispose();

    /// <summary>
    /// Only absolute web addresses are kept from the other server, without repeats, and a long name is cut short.
    /// True: a server cannot plant odd schemes, blank addresses, or a huge name in this server's config.
    /// False: a crafted join could store a file: address or bloat the config.
    /// </summary>
    [Fact]
    public void Accept_MessyDetails_KeepsOnlyCleanOnes()
    {
        var a = _network.Add("a");
        var b = _network.Add("b");

        var entry = a.Book.Accept(PublicIdentity.Of(b.Identity.Get()), new string('n', 500), ServerRole.Server, new[] { " ", "file:///etc", "https://b.test/", "HTTPS://B.TEST", null, "http://b.lan:8096" }, false);

        Assert.Equal("https://b.test", entry.Url);
        Assert.Equal("http://b.lan:8096", Assert.Single(entry.AlternativeUrls).Url);
        Assert.Equal(100, entry.ServerName.Length);
    }

    /// <summary>
    /// A new connection takes the default offered libraries.
    /// True: a server that joins is offered what this server offers by default, with no step per connection.
    /// False: every new connection would start with nothing offered, or with a list that does not follow the default.
    /// </summary>
    [Fact]
    public void Accept_NewConnection_TakesTheDefaultLibraries()
    {
        var a = _network.Add("a");
        var b = _network.Add("b");
        a.Config.Configuration.DefaultOfferedLibraryIds.Add("movies");

        var entry = a.Book.Accept(PublicIdentity.Of(b.Identity.Get()), "b", ServerRole.Server, new[] { "https://b.test" }, false);

        Assert.True(entry.OfferDefaultLibraries);
        Assert.Equal(new[] { "movies" }, entry.OfferedLibraryIds);
    }

    /// <summary>
    /// A server with a known ID but other keys is refused.
    /// True: a clone or a stolen ID cannot take over an existing connection.
    /// False: anyone with the ID could replace the keys.
    /// </summary>
    [Fact]
    public void Accept_SameIdOtherKeys_Throws()
    {
        var a = _network.Add("a");
        var b = _network.Add("b");
        var real = PublicIdentity.Of(b.Identity.Get());
        a.Book.Accept(real, "b", ServerRole.Server, Array.Empty<string>(), false);

        var clone = new PublicIdentity(real.ServerId, real.SigningPublicKey, real.ExchangePublicKey, "other-marker");

        Assert.ThrowsAny<InvalidOperationException>(() => a.Book.Accept(clone, "b", ServerRole.Server, Array.Empty<string>(), false));
    }

    /// <summary>
    /// Cutting a connection returns its entry, and a cut manager leaves no manager.
    /// True: the caller can forget the entry's rows, and no cut server keeps managing this one.
    /// False: rows would be left behind, or a cut server could still manage.
    /// </summary>
    [Fact]
    public void Cut_Manager_ReturnsEntryAndClearsManager()
    {
        var a = _network.Add("a");
        var b = _network.Add("b");
        var entry = a.Book.Accept(PublicIdentity.Of(b.Identity.Get()), "b", ServerRole.Server, Array.Empty<string>(), false);
        a.Config.Configuration.ManagerServerId = b.ServerId;

        var gone = a.Book.Disconnect(b.ServerId);

        Assert.Equal(entry.Key, gone?.Key);
        Assert.Empty(a.Config.Configuration.ManagerServerId);
        Assert.Null(a.Book.Disconnect(b.ServerId));
    }
}
