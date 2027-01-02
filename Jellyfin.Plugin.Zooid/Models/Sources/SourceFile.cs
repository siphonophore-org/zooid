namespace Jellyfin.Plugin.Zooid.Models.Sources;

/// <summary>What a server can give of a file, best first for a server that wants it converted.</summary>
public enum SourceFile
{
    /// <summary>A copy already converted with the settings this server wants.</summary>
    MatchingCopy,

    /// <summary>The original, which it converts for this server.</summary>
    Convertible,

    /// <summary>The original as it is.</summary>
    Original,

    /// <summary>A copy converted with other settings.</summary>
    OtherCopy
}
