namespace Jellyfin.Plugin.Zooid.Models.ContentSync;

/// <summary>
/// Which versions of a title a path keeps when servers offer different files for it.
/// </summary>
public enum VersionRule
{
    /// <summary>Higher resolution, then HDR, then bitrate, then audio, then rank.</summary>
    HighestQuality = 0,

    /// <summary>The smallest file.</summary>
    Smallest = 1,

    /// <summary>The version added most recently on the server where it was first added.</summary>
    Newest = 2,

    /// <summary>The version from the highest ranked origin.</summary>
    Ranked = 3,

    /// <summary>The first version to arrive.</summary>
    KeepWhatIHave = 4
}
