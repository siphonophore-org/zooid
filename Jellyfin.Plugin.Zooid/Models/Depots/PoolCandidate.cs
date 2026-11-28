using System.Collections.Generic;
using Jellyfin.Plugin.Zooid.Models.ContentSync;

namespace Jellyfin.Plugin.Zooid.Models.Depots;

/// <summary>
/// One whole title this server links to, which its pool cache may hold.
/// </summary>
/// <param name="Plan">The title as the planner scores it.</param>
/// <param name="ServerKey">The key of the source's server entry here.</param>
/// <param name="SourceServerId">The source's server ID.</param>
/// <param name="Rows">The link rows of every file of the title.</param>
public sealed record PoolCandidate(PlanTitle Plan, string ServerKey, string SourceServerId, IReadOnlyList<SyncItem> Rows);
