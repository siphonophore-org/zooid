namespace Jellyfin.Plugin.Zooid.Models.Depots;

/// <summary>
/// The pool cache's state, as the Storage tool shows it.
/// </summary>
public sealed class PoolSummary
{
    /// <summary>Gets or sets a value indicating whether this server has a pool share.</summary>
    public bool Enabled { get; set; }

    /// <summary>Gets or sets a value indicating whether the pool was set up. Until the next Sync Content run, it holds nothing.</summary>
    public bool SetUp { get; set; }

    /// <summary>Gets or sets a value indicating whether the pool's storage is here. While a set up pool's is not, the pool reads Storage offline.</summary>
    public bool Online { get; set; }

    /// <summary>Gets or sets what the pool holds, in bytes.</summary>
    public long UsedBytes { get; set; }

    /// <summary>Gets or sets the most the pool may hold, in bytes.</summary>
    public long LimitBytes { get; set; }

    /// <summary>Gets or sets how many titles the pool holds.</summary>
    public int Titles { get; set; }

    /// <summary>Gets or sets what pool fills and pool serving moved this month, in bytes.</summary>
    public long MonthUsedBytes { get; set; }

    /// <summary>Gets or sets Monthly data in bytes, or 0 for no limit.</summary>
    public long MonthLimitBytes { get; set; }
}
