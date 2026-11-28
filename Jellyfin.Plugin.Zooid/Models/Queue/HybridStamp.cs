using System;
using System.Globalization;

namespace Jellyfin.Plugin.Zooid.Models.Queue;

/// <summary>
/// A hybrid clock stamp on an edit: the wall time, a counter for edits in the same millisecond or behind a fast clock, and the server it was made on.
/// Stamps stay in order across servers whose clocks drift, so an edit forwarded through the web is applied once and never loses to an older one.
/// </summary>
/// <param name="WallMs">The wall time in Unix milliseconds, never behind any stamp this server has seen.</param>
/// <param name="Counter">The count within that millisecond.</param>
/// <param name="ServerId">The server the edit was made on, which breaks ties.</param>
public sealed record HybridStamp(long WallMs, int Counter, string ServerId) : IComparable<HybridStamp>
{
    /// <inheritdoc />
    public int CompareTo(HybridStamp? other)
    {
        if (other is null)
        {
            return 1;
        }

        var wall = WallMs.CompareTo(other.WallMs);
        if (wall != 0)
        {
            return wall;
        }

        var counter = Counter.CompareTo(other.Counter);
        return counter != 0 ? counter : string.CompareOrdinal(ServerId, other.ServerId);
    }

    /// <summary>
    /// Writes the stamp as text that sorts like the stamp.
    /// </summary>
    /// <returns>The text.</returns>
    public override string ToString() =>
        WallMs.ToString("D15", CultureInfo.InvariantCulture) + "." + Counter.ToString("D6", CultureInfo.InvariantCulture) + "." + ServerId;

    /// <summary>
    /// Reads a stamp from <see cref="ToString"/>.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <returns>The stamp, or null when malformed.</returns>
    public static HybridStamp? Parse(string? text)
    {
        var parts = text?.Split('.', 3);
        if (parts is not { Length: 3 }
            || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var wall)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var counter)
            || parts[2].Length == 0)
        {
            return null;
        }

        return new HybridStamp(wall, counter, parts[2]);
    }

    /// <summary>Compares two stamps.</summary>
    /// <param name="left">The first.</param>
    /// <param name="right">The second.</param>
    /// <returns>Whether the first is later.</returns>
    public static bool operator >(HybridStamp? left, HybridStamp? right) => left is not null && left.CompareTo(right) > 0;

    /// <summary>Compares two stamps.</summary>
    /// <param name="left">The first.</param>
    /// <param name="right">The second.</param>
    /// <returns>Whether the first is earlier.</returns>
    public static bool operator <(HybridStamp? left, HybridStamp? right) => right is not null && right.CompareTo(left) > 0;

    /// <summary>Compares two stamps.</summary>
    /// <param name="left">The first.</param>
    /// <param name="right">The second.</param>
    /// <returns>Whether the first is later or the same.</returns>
    public static bool operator >=(HybridStamp? left, HybridStamp? right) => !(left < right);

    /// <summary>Compares two stamps.</summary>
    /// <param name="left">The first.</param>
    /// <param name="right">The second.</param>
    /// <returns>Whether the first is earlier or the same.</returns>
    public static bool operator <=(HybridStamp? left, HybridStamp? right) => !(left > right);
}
