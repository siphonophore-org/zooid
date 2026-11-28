using System.Collections.Generic;

namespace Jellyfin.Plugin.Zooid.Models.Depots;

/// <summary>
/// How often each item was played in the last 30 days, summed over the source's users. It names no user.
/// </summary>
public sealed class PlaysAnswer
{
    /// <summary>Gets or sets the plays, by item ID. An item the caller is not offered is left out.</summary>
    public Dictionary<string, int> Plays { get; set; } = new();
}
