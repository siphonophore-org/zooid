using System.Collections.Generic;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.ContentSync.Configuration;
using Jellyfin.Plugin.Zooid.Models.Depots;

namespace Jellyfin.Plugin.Zooid.Models.Manage;

/// <summary>What a managed server shows its manager: its cache settings, its pool, and its connections.</summary>
public sealed class ManagedServer
{
    /// <summary>Gets or sets the managed server's name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the server ID of the manager, which is the caller.</summary>
    public string ManagerServerId { get; set; } = string.Empty;

    /// <summary>Gets or sets the cache settings.</summary>
    public ManagedCacheSettings Cache { get; set; } = new();

    /// <summary>Gets or sets the pool cache's state.</summary>
    public PoolSummary Pool { get; set; } = new();

    /// <summary>Gets or sets the managed server's connections, in rank order.</summary>
    public List<SourceServer> Servers { get; set; } = new();

    /// <summary>Gets or sets the libraries offered to every connection that takes the default.</summary>
    public List<string> DefaultOfferedLibraryIds { get; set; } = new();

    /// <summary>Gets or sets the managed server's libraries.</summary>
    public List<LibraryDto> Libraries { get; set; } = new();

    /// <summary>Gets or sets the managed server's users.</summary>
    public List<ManagedUser> Users { get; set; } = new();
}
