namespace Jellyfin.Plugin.Zooid.Models.Queue;

/// <summary>
/// What kind of object a hint describes. Each kind has its own key shape and its own apply code on
/// the receiver.
/// </summary>
public enum HintKind
{
    /// <summary>A media file that appeared on the origin. The key is the origin's item id.</summary>
    Content = 0,

    /// <summary>Metadata, images, people, and studios of one library item. The key is the origin's item id.</summary>
    Metadata = 1,

    /// <summary>A person's own metadata and images. The key is the person's name.</summary>
    People = 2
}
