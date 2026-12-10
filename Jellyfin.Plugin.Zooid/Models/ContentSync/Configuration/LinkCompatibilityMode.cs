namespace Jellyfin.Plugin.Zooid.Models.ContentSync.Configuration;

/// <summary>
/// Whether this server plays links for clients that send no token, such as Kodi and Android, whose players
/// fetch a stream with only the play session a signed-in request opened.
/// </summary>
public enum LinkCompatibilityMode
{
    /// <summary>A stream with no token is refused.</summary>
    Disabled = 0,

    /// <summary>A stream with no token plays only from the link cache. A file not yet cached is queued.</summary>
    CachedOnly = 1,

    /// <summary>
    /// A stream with no token plays from the link cache, or else from a source that allows compatibility mode for
    /// this server. A source that does not allow it plays only from the cache.
    /// </summary>
    Enabled = 2
}
