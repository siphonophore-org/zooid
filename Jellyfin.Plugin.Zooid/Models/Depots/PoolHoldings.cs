using System.Collections.Generic;
using Jellyfin.Plugin.Zooid.Models.Configuration;

namespace Jellyfin.Plugin.Zooid.Models.Depots;

/// <summary>
/// What a holder answers about its pool cache: how much it may hold, what it holds, and how it rates the caller as a reader.
/// </summary>
public sealed class PoolHoldings
{
    /// <summary>Gets or sets how much the pool cache may hold, in bytes.</summary>
    public long PoolBytes { get; set; }

    /// <summary>Gets or sets how the holder rates the caller as a reader.</summary>
    public ReaderRating ReaderRating { get; set; } = ReaderRating.Medium;

    /// <summary>Gets or sets how much the pool cache holds, in bytes.</summary>
    public long UsedBytes { get; set; }

    /// <summary>Gets or sets the titles the holder links and so can fill.</summary>
    public List<string> Linkable { get; set; } = new();

    /// <summary>Gets or sets the titles held.</summary>
    public List<HeldTitle> Titles { get; set; } = new();
}
