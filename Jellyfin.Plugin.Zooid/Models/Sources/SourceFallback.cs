namespace Jellyfin.Plugin.Zooid.Models.Sources;

/// <summary>Which file is taken when no server has or makes the format this one wants.</summary>
public enum SourceFallback
{
    /// <summary>The file with the fewest parts outside the profile.</summary>
    Closest,

    /// <summary>The file with the highest bitrate.</summary>
    HighestQuality,

    /// <summary>The smallest file.</summary>
    SmallestFile,

    /// <summary>Whatever the server highest in the Connections list has.</summary>
    FirstAvailable
}
