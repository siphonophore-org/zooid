using System;
using System.Collections.Generic;

namespace Jellyfin.Plugin.Zooid.Models.Depots;

/// <summary>
/// One depot a manager plans for.
/// </summary>
/// <param name="DepotId">The depot's server ID.</param>
/// <param name="PoolBytes">How much its pool cache may hold.</param>
/// <param name="Held">The titles it holds now.</param>
/// <param name="Playing">The titles it serves now, which never go.</param>
/// <param name="LastFilmSwapUtc">When it last swapped in a film, or null.</param>
/// <param name="LastSeriesSwapUtc">When it last swapped in a series, or null.</param>
/// <param name="CanFill">The titles it links and so can fill, or null for any.</param>
/// <param name="UsedBytes">How much its pool cache holds, as it said, which counts titles this plan does not know.</param>
public sealed record PlanDepot(
    string DepotId,
    long PoolBytes,
    IReadOnlySet<string> Held,
    IReadOnlySet<string> Playing,
    DateTime? LastFilmSwapUtc,
    DateTime? LastSeriesSwapUtc,
    IReadOnlySet<string>? CanFill = null,
    long UsedBytes = 0);
