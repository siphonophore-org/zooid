using System.Collections.Generic;

namespace Jellyfin.Plugin.Zooid.Models.Queue;

/// <summary>A receiver telling an origin that hints are done.</summary>
public class CompleteRequest
{
    /// <summary>Gets or sets the finished hints.</summary>
    public List<CompletedHint> Items { get; set; } = new();
}
