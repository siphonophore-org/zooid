using Jellyfin.Plugin.Zooid.Configuration;

namespace Jellyfin.Plugin.Zooid.Services.Configuration;

/// <summary>
/// Reads and saves the plugin configuration.
/// </summary>
public interface IPluginConfigurationManager
{
    /// <summary>Gets the current plugin configuration.</summary>
    PluginConfiguration Configuration { get; }

    /// <summary>
    /// Saves the current configuration to disk.
    /// </summary>
    void SaveConfiguration();

    /// <summary>
    /// Saves new settings in place of the current ones, as a save from the settings page does, so the same checks and clean up run.
    /// </summary>
    /// <param name="configuration">The new settings.</param>
    void ReplaceConfiguration(PluginConfiguration configuration);

    /// <summary>
    /// Gets the configured temp download path, falling back to the cache directory.
    /// </summary>
    /// <returns>The folder downloads are written to before they move into a library.</returns>
    string GetTempDownloadPath();

    /// <summary>Gets this server's name.</summary>
    string LocalServerName { get; }

    /// <summary>Gets the plugin version.</summary>
    string PluginVersion { get; }
}
