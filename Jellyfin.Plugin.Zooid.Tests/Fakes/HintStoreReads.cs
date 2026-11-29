using System.Collections.Generic;
using Jellyfin.Plugin.Zooid.Models.Queue;
using Jellyfin.Plugin.Zooid.Services.Queue;

namespace Jellyfin.Plugin.Zooid.Tests.Fakes;

/// <summary>
/// Reads every row of a hint store at once, so a test can assert on the whole queue.
/// </summary>
public static class HintStoreReads
{
    /// <summary>
    /// Reads every row owed to peers, newest first.
    /// </summary>
    /// <param name="store">The store to read.</param>
    /// <returns>The rows.</returns>
    public static IList<OutboundHint> GetAll(this OutboundHintStore store) => store.GetRecent(int.MaxValue);

    /// <summary>
    /// Reads every row peers sent, oldest first.
    /// </summary>
    /// <param name="store">The store to read.</param>
    /// <returns>The rows.</returns>
    public static IList<InboundHint> GetAll(this InboundHintStore store) => store.GetOldest(int.MaxValue);
}
