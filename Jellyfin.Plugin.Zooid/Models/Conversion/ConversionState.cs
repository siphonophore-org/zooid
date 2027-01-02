namespace Jellyfin.Plugin.Zooid.Models.Conversion;

/// <summary>How far a source is with a converted download.</summary>
public enum ConversionState
{
    /// <summary>The file needs no conversion, or this server converts none, so the original is taken.</summary>
    Original = 0,

    /// <summary>The conversion waits for its turn.</summary>
    Queued = 1,

    /// <summary>The file is being converted.</summary>
    Working = 2,

    /// <summary>The converted file can be downloaded.</summary>
    Ready = 3,

    /// <summary>The conversion failed.</summary>
    Failed = 4
}
