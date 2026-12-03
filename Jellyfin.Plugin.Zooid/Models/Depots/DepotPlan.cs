using System.Collections.Generic;

namespace Jellyfin.Plugin.Zooid.Models.Depots;

/// <summary>
/// What a manager tells its depots to fill and drop this run.
/// </summary>
/// <param name="Fills">Depot and title pairs to fill, best first.</param>
/// <param name="Drops">Depot and title pairs to drop.</param>
/// <param name="Swaps">The fills that swap a title in for a full depot's worst, which start that depot's swap wait.</param>
/// <param name="SwapOuts">For each swap, the title it replaces, which is dropped only once the swap's own title fills.</param>
public sealed record DepotPlan(
    IReadOnlyList<(string DepotId, string TitleId)> Fills,
    IReadOnlyList<(string DepotId, string TitleId)> Drops,
    IReadOnlyList<(string DepotId, string TitleId)> Swaps,
    IReadOnlyList<(string DepotId, string OutTitleId, string InTitleId)>? SwapOuts = null);
