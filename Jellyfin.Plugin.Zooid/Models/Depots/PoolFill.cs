namespace Jellyfin.Plugin.Zooid.Models.Depots;

/// <summary>
/// How one pool fill ended.
/// </summary>
public enum PoolFill
{
    /// <summary>The file is now in the pool cache.</summary>
    Filled = 0,

    /// <summary>The pool cache already held it.</summary>
    Held = 1,

    /// <summary>Its source has no piece list for it yet, so it waits for a later run.</summary>
    Waiting = 2,

    /// <summary>Neither the pool's share nor Cache size has room for it.</summary>
    NoRoom = 3,

    /// <summary>Monthly data is used up, so no more fills run this month.</summary>
    DataReached = 4,

    /// <summary>The download or its check failed, and a later run tries again.</summary>
    Failed = 5,

    /// <summary>The run filled as much as Fill per run allows, and the next run goes on.</summary>
    RunLimitReached = 6
}
