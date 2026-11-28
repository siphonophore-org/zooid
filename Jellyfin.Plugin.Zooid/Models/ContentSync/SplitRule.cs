namespace Jellyfin.Plugin.Zooid.Models.ContentSync;

/// <summary>
/// How a library split across several paths picks the path for a new title folder.
/// </summary>
public enum SplitRule
{
    /// <summary>The path that is least full by share, so every path fills at the same rate.</summary>
    Balanced = 0,

    /// <summary>The first path until it is full, then the next.</summary>
    FillInOrder = 1
}
