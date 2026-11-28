using System;
using System.Collections.Generic;
using System.Linq;

namespace Jellyfin.Plugin.Zooid.Models.Depots;

/// <summary>
/// One title in the Storage tool's Pool table.
/// </summary>
public sealed class PoolTitleRow
{
    /// <summary>Gets or sets the title's key.</summary>
    public string TitleId { get; set; } = string.Empty;

    /// <summary>Gets or sets the title folder's name on its source.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the name of the source it was filled from, or empty when that connection is gone.</summary>
    public string Source { get; set; } = string.Empty;

    /// <summary>Gets or sets why the title is held.</summary>
    public PoolReason Reason { get; set; }

    /// <summary>Gets or sets its score in the last plan.</summary>
    public double Score { get; set; }

    /// <summary>Gets or sets the size of its held files, in bytes.</summary>
    public long Bytes { get; set; }

    /// <summary>Gets or sets when any of its files was last read, in UTC, or null when none was.</summary>
    public DateTime? LastReadUtc { get; set; }

    /// <summary>
    /// Builds the row for a title from its held files.
    /// </summary>
    /// <param name="titleId">The title's key, the source's server ID and the title folder's path there.</param>
    /// <param name="files">Its held files, at least one.</param>
    /// <param name="source">The source's name here, or null when that connection is gone.</param>
    /// <returns>The row.</returns>
    public static PoolTitleRow Of(string titleId, IReadOnlyList<PoolEntry> files, string? source)
    {
        ArgumentNullException.ThrowIfNull(titleId);
        ArgumentNullException.ThrowIfNull(files);
        var path = titleId[(titleId.IndexOf('|', StringComparison.Ordinal) + 1)..].TrimEnd('/', '\\');
        var cut = path.AsSpan().LastIndexOfAny('/', '\\');
        return new PoolTitleRow
        {
            TitleId = titleId,
            Name = cut >= 0 ? path[(cut + 1)..] : path,
            Source = source ?? string.Empty,
            Reason = files[0].Reason,
            Score = files.Max(f => f.Score),
            Bytes = files.Sum(f => f.Size),
            LastReadUtc = files.Max(f => f.LastReadUtc)
        };
    }
}
