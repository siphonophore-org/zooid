using System.Collections.Generic;

namespace Jellyfin.Plugin.Zooid.Models.Export;

/// <summary>
/// How an exported item is found on another server: provider IDs first, then season and episode of its series, then its path in its library.
/// </summary>
public sealed class ExportedItemKey
{
    /// <summary>Gets or sets the kind of item, such as Movie or Episode.</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>Gets or sets its name, for the report.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets its provider IDs.</summary>
    public Dictionary<string, string> ProviderIds { get; set; } = new();

    /// <summary>Gets or sets, for an episode, its series' provider IDs.</summary>
    public Dictionary<string, string> SeriesProviderIds { get; set; } = new();

    /// <summary>Gets or sets, for an episode, its season number.</summary>
    public int? Season { get; set; }

    /// <summary>Gets or sets, for an episode, its episode number.</summary>
    public int? Episode { get; set; }

    /// <summary>Gets or sets the name of its library.</summary>
    public string Library { get; set; } = string.Empty;

    /// <summary>Gets or sets its path inside the library's folder, with forward slashes.</summary>
    public string RelativePath { get; set; } = string.Empty;
}
