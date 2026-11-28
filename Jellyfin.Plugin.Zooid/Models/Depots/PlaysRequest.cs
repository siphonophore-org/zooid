using System.Collections.Generic;

namespace Jellyfin.Plugin.Zooid.Models.Depots;

/// <summary>
/// Asks a source how often each of its items was played lately.
/// </summary>
public sealed class PlaysRequest
{
    /// <summary>The most items one request may name.</summary>
    public const int MaxItems = 2000;

    /// <summary>Gets or sets the items, by their ID on the source.</summary>
    public List<string> ItemIds { get; set; } = new();
}
