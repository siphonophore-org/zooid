using System;
using System.IO;
using Jellyfin.Plugin.Zooid.Api;
using Jellyfin.Plugin.Zooid.Configuration;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Microsoft.Extensions.Logging.Abstractions;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Tests.Fakes;

/// <summary>
/// One simulated server for connection tests: its own identity, connection files, configuration, and services.
/// </summary>
public sealed class ConnectNode : IDisposable
{
    private readonly ConnectNetwork _network;
    private ControllerTestHarness? _harness;
    private DisconnectService? _disconnects;

    /// <summary>
    /// Initializes a new instance of the <see cref="ConnectNode"/> class.
    /// </summary>
    /// <param name="network">The network the node joins.</param>
    /// <param name="name">The node's name, which is also its address host.</param>
    /// <param name="folder">The folder its files go in.</param>
    public ConnectNode(ConnectNetwork network, string name, string folder)
    {
        ArgumentNullException.ThrowIfNull(network);
        _network = network;
        Name = name;
        Url = "https://" + name + ".test";
        var secrets = new SecretProtector("tests", NullLogger.Instance);
        Config = new FakeConfigManager(new PluginConfiguration());
        Config.Configuration.OwnUrls.Add(Url);
        Identity = new IdentityStore(Path.Combine(folder, name, IdentityStore.FileName), secrets, network.Clock, NullLogger<IdentityStore>.Instance);
        Store = new ConnectStore(Path.Combine(folder, name, ConnectStore.FileName), secrets, NullLogger<ConnectStore>.Instance);
        Keys = new PairKeyCache(Identity);
        Directory = new ConfigConnectionDirectory(Config);
        Book = new ConnectionBook(Config, Keys, NullLogger<ConnectionBook>.Instance);
        Lock = new AddressLock(network.Clock, NullLogger<AddressLock>.Instance);
        Verifier = new RequestVerifier(Identity, Directory, Keys, new NonceCache(network.Clock), Lock, network.Clock);
        Signer = new RequestSigner(Identity, Keys, new ClockOffsets(), network.Clock);
        Filter = new ZooidSignedFilter(Verifier, Identity, Keys, Directory, network.Clock, NullLogger<ZooidSignedFilter>.Instance);
        Peers = new PeerCaller(network.HttpFactoryFor(this), new UrlChooser(network.Clock));
        Joins = new JoinService(Identity, Store, Book, Config, network.Transport, network.Clock, NullLogger<JoinService>.Instance);
        Introductions = new IntroductionService(Identity, Store, Book, Config, Peers, network.Transport, network.Clock, NullLogger<IntroductionService>.Instance);
    }

    /// <summary>Gets the node's name.</summary>
    public string Name { get; }

    /// <summary>Gets the node's address.</summary>
    public string Url { get; }

    /// <summary>Gets the node's configuration.</summary>
    public FakeConfigManager Config { get; }

    /// <summary>Gets the node's identity.</summary>
    public IdentityStore Identity { get; }

    /// <summary>Gets what the node is still connecting.</summary>
    public ConnectStore Store { get; }

    /// <summary>Gets the node's pair keys.</summary>
    public PairKeyCache Keys { get; }

    /// <summary>Gets the node's connection lookup.</summary>
    public ConfigConnectionDirectory Directory { get; }

    /// <summary>Gets the node's connections.</summary>
    public ConnectionBook Book { get; }

    /// <summary>Gets the node's address locks, which remember where each connection last called from.</summary>
    public AddressLock Lock { get; }

    /// <summary>Gets the node's request checks.</summary>
    public RequestVerifier Verifier { get; }

    /// <summary>Gets the node's signed route filter, which checks every call it gets and signs each answer.</summary>
    public ZooidSignedFilter Filter { get; }

    /// <summary>Gets the node's request signer.</summary>
    public RequestSigner Signer { get; }

    /// <summary>Gets the node's signed caller.</summary>
    public PeerCaller Peers { get; }

    /// <summary>Gets the node's join service.</summary>
    public JoinService Joins { get; }

    /// <summary>Gets the node's introduction service.</summary>
    public IntroductionService Introductions { get; }

    /// <summary>Gets the node's server ID.</summary>
    public string ServerId => Identity.ServerId();

    /// <summary>Gets the node's sync database and stores, built on first use.</summary>
    public ControllerTestHarness Harness => _harness ??= new ControllerTestHarness();

    /// <summary>Gets the node's disconnects, over its own sync database, built on first use.</summary>
    public DisconnectService Disconnects => _disconnects ??= new DisconnectService(
        Book,
        new ConnectionRows(Harness.Content, Harness.Metadata, Harness.People, Harness.Outbound, Harness.Inbound, Harness.Library, NullLogger<ConnectionRows>.Instance),
        Peers,
        _network.Clock,
        NullLogger<DisconnectService>.Instance);

    /// <summary>
    /// Finds this node's connection to another node.
    /// </summary>
    /// <param name="other">The other node.</param>
    /// <returns>The connection's entry, or null when there is none.</returns>
    public Jellyfin.Plugin.Zooid.Models.Configuration.SourceServer? EntryFor(ConnectNode other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Book.Find(other.ServerId);
    }

    /// <inheritdoc />
    public void Dispose() => _harness?.Dispose();
}
