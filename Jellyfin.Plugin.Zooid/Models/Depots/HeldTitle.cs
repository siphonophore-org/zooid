using System.Collections.Generic;

namespace Jellyfin.Plugin.Zooid.Models.Depots;

/// <summary>
/// One title a holder keeps in its pool cache, keyed by its source's server ID and its title folder there.
/// </summary>
public sealed class HeldTitle
{
    /// <summary>Gets or sets the title's key.</summary>
    public string TitleId { get; set; } = string.Empty;

    /// <summary>Gets or sets the files it keeps of the title.</summary>
    public List<HeldFile> Files { get; set; } = new();
}
