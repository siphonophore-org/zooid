using System;
using System.Linq;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using Microsoft.Extensions.Logging;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.Manage;

/// <summary>Records which connections name this server as their manager, so the Connections page can offer to manage them.</summary>
public static class ManagedMarks
{
    /// <summary>Records whether a connection names this server as its manager, saving only on a change.</summary>
    /// <param name="config">Reads and saves the settings.</param>
    /// <param name="serverId">The connection's server ID.</param>
    /// <param name="managed">Whether it names this server as its manager.</param>
    /// <param name="logger">Writes log entries.</param>
    /// <returns><c>true</c> when the mark changed.</returns>
    public static bool Mark(IPluginConfigurationManager config, string serverId, bool managed, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(logger);
        lock (ConfigurationSaveLock.Sync)
        {
            var entry = config.Configuration.Servers.FirstOrDefault(s => s.Identity?.Accepted == true && string.Equals(s.PeerId, serverId, StringComparison.Ordinal));
            if (entry is null || entry.ManagedHere == managed)
            {
                return false;
            }

            entry.ManagedHere = managed;
            config.SaveConfiguration();
            if (managed)
            {
                logger.LogInformation("'{Server}' names this server as its manager", FormatUtilities.SanitizeForLog(entry.DisplayName));
            }
            else
            {
                logger.LogInformation("'{Server}' does not name this server as its manager", FormatUtilities.SanitizeForLog(entry.DisplayName));
            }
            return true;
        }
    }
}
