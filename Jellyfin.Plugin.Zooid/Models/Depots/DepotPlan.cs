using System.Collections.Generic;

namespace Jellyfin.Plugin.Zooid.Models.Depots;

/// <summary>
/// What a manager tells its depots to fill and drop this run.
/// </summary>
/// <param name="Fills">Depot and title pairs to fill, best first.</param>
/// <param name="Drops">Depot and title pairs to drop.</param>
public sealed record DepotPlan(IReadOnlyList<(string DepotId, string TitleId)> Fills, IReadOnlyList<(string DepotId, string TitleId)> Drops);
