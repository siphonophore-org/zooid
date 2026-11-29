using System.Collections.Generic;

namespace Jellyfin.Plugin.Zooid.Models.Depots;

/// <summary>
/// Asks a holder what its pool cache holds, with a vouch from each source whose titles the caller may be told.
/// </summary>
public sealed class HoldingsRequest
{
    /// <summary>Gets or sets the vouches, one for each source that vouched for the caller.</summary>
    public List<HoldingsVouch> Vouches { get; set; } = new();
}
