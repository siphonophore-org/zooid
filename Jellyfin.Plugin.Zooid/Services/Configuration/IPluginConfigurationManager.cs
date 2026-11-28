using Jellyfin.Plugin.Zooid.Configuration;

namespace Jellyfin.Plugin.Zooid.Services.Configuration;

/// <summary>
/// Reads and saves the plugin configuration and resolves the secrets it holds.
/// </summary>
public interface IPluginConfigurationManager
{
    /// <summary>Gets the current plugin configuration.</summary>
    PluginConfiguration Configuration { get; }

    /// <summary>
    /// Decrypts a stored API key for use. A key stored in plaintext passes through unchanged.
    /// </summary>
    /// <param name="protectedKey">The key as stored on a server entry.</param>
    /// <returns>The usable key.</returns>
    string DecryptApiKey(string protectedKey);

    /// <summary>
    /// Saves the current configuration to disk, protecting every API key first.
    /// </summary>
    void SaveConfiguration();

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
