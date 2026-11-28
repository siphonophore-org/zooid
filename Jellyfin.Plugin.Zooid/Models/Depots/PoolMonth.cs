namespace Jellyfin.Plugin.Zooid.Models.Depots;

/// <summary>
/// What pool fills and pool serving moved in one month.
/// </summary>
public sealed class PoolMonth
{
    /// <summary>Gets or sets the month, as yyyy-MM in UTC.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the bytes moved.</summary>
    public long Bytes { get; set; }
}
