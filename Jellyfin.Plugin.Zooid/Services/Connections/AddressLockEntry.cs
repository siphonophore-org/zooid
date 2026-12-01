using System;
using System.Linq;
using System.Net;

namespace Jellyfin.Plugin.Zooid.Services.Connections;

/// <summary>
/// Reads one entry of a connection's address lock: an address, a range of addresses, or a host name.
/// </summary>
public static class AddressLockEntry
{
    private const int MaxHostLength = 253;
    private const int MaxLabelLength = 63;

    /// <summary>
    /// Reads an entry as a range, which a single address also is.
    /// </summary>
    /// <param name="entry">The entry as saved.</param>
    /// <param name="network">The range the entry names, a single address being one exactly that wide.</param>
    /// <returns><c>true</c> when the entry is an address or a range.</returns>
    public static bool TryRange(string? entry, out IPNetwork network)
    {
        var text = (entry ?? string.Empty).Trim();
        if (IPNetwork.TryParse(text, out network))
        {
            return true;
        }

        if (IPAddress.TryParse(text, out var single))
        {
            network = new IPNetwork(single, single.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? 128 : 32);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Reads an entry as a host name, such as <c>example.com</c>, lowercased and without a closing dot.
    /// </summary>
    /// <param name="entry">The entry as saved.</param>
    /// <param name="host">The host name, or an empty string.</param>
    /// <returns><c>true</c> when the entry is a host name and not an address.</returns>
    public static bool TryHost(string? entry, out string host)
    {
        host = string.Empty;
        var text = (entry ?? string.Empty).Trim().TrimEnd('.').ToLowerInvariant();
        if (text.Length == 0 || text.Length > MaxHostLength || TryRange(text, out _))
        {
            return false;
        }

        var labels = text.Split('.');
        foreach (var label in labels)
        {
            if (!LabelHolds(label))
            {
                return false;
            }
        }

        // A last label of digits alone is a mistyped address, never a real top level name.
        if (labels[^1].All(char.IsAsciiDigit))
        {
            return false;
        }

        host = text;
        return true;
    }

    /// <summary>
    /// Checks that an entry is an address, a range, or a host name.
    /// </summary>
    /// <param name="entry">The entry as saved.</param>
    /// <returns><c>true</c> when the lock can use the entry.</returns>
    public static bool Valid(string? entry) => TryRange(entry, out _) || TryHost(entry, out _);

    private static bool LabelHolds(string label)
    {
        if (label.Length == 0 || label.Length > MaxLabelLength || label[0] == '-' || label[^1] == '-')
        {
            return false;
        }

        foreach (var c in label)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c == '-'))
            {
                return false;
            }
        }

        return true;
    }
}
