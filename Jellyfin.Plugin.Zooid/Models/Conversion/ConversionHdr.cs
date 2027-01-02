namespace Jellyfin.Plugin.Zooid.Models.Conversion;

/// <summary>What happens to HDR video.</summary>
public enum ConversionHdr
{
    /// <summary>All HDR becomes SDR.</summary>
    ToneMap = 0,

    /// <summary>HDR10 and HLG stay, and anything else becomes its HDR10 or HLG base, or SDR when it has none.</summary>
    KeepSimple = 1,

    /// <summary>Every kind of HDR the codec can hold stays.</summary>
    KeepAll = 2
}
