namespace Jellyfin.Plugin.Zooid.Models.Depots;

/// <summary>
/// Why a title is in the pool cache: the part of its plan score that weighs most.
/// </summary>
public enum PoolReason
{
    /// <summary>It was added to its source lately.</summary>
    New = 0,

    /// <summary>People are watching it.</summary>
    Watching = 1,

    /// <summary>The month's random pick.</summary>
    Random = 2
}
