namespace Jellyfin.Plugin.Zooid.Models.Connections;

/// <summary>
/// What a waiting connection request is.
/// </summary>
public enum PendingKind
{
    /// <summary>A server used one of this server's join codes that waits for an answer.</summary>
    Join = 0,

    /// <summary>A connected server asks this one to agree to meet another.</summary>
    IntroduceAsk = 1,

    /// <summary>A connected server introduces another, which already agreed.</summary>
    Introduction = 2
}
