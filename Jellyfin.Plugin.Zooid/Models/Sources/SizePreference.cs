namespace Jellyfin.Plugin.Zooid.Models.Sources;

/// <summary>Which size wins when no server has or makes the format this one wants.</summary>
public enum SizePreference
{
    /// <summary>Size does not matter.</summary>
    Any,

    /// <summary>The biggest file.</summary>
    Biggest,

    /// <summary>The smallest file.</summary>
    Smallest
}
