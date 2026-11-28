namespace Jellyfin.Plugin.Zooid.Models.Configuration;

/// <summary>
/// How a server ranks a connection that reads from it. A reader picks servers that rate it higher.
/// </summary>
public enum ReaderRating
{
    /// <summary>Read from this server only when nothing else can serve.</summary>
    None = 0,

    /// <summary>Prefer other servers.</summary>
    Low = 1,

    /// <summary>The default.</summary>
    Medium = 2,

    /// <summary>Prefer this server.</summary>
    High = 3
}
