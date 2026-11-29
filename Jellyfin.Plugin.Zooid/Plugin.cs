using System;
using System.Collections.Generic;
using System.IO;
using Jellyfin.Plugin.Zooid.Configuration;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Services.ContentSync.Downloads;
using Jellyfin.Plugin.Zooid.Services.Database;
using Siphonophore.Stolon;
using Jellyfin.Plugin.Zooid.Utilities;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Zooid;

/// <summary>
/// The Zooid plugin. It is sealed because its constructor calls the virtual <c>SaveConfiguration</c>.
/// </summary>
public sealed class Plugin : PluginBase<Plugin, PluginConfiguration>
{
    /// <summary>
    /// The name the secret key folder, application name, and purpose derive from. Changing it makes every stored secret unreadable.
    /// </summary>
    public const string SecretsName = "Jellyfin.Plugin.Zooid";

    // Set before the base constructor runs, which saves the settings.
    private readonly object _fileLock = new();

    private readonly ILogger<Plugin> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="Plugin"/> class.
    /// </summary>
    /// <param name="applicationPaths">Gives the data and cache paths.</param>
    /// <param name="xmlSerializer">Reads and writes the settings file.</param>
    /// <param name="serverConfig">Gives the server's display language, for the text the server writes for everyone.</param>
    /// <param name="logger">Writes log entries.</param>
    public Plugin(
        IApplicationPaths applicationPaths,
        IXmlSerializer xmlSerializer,
        IServerConfigurationManager serverConfig,
        ILogger<Plugin> logger)
        : base(applicationPaths, xmlSerializer)
    {
        _logger = logger;
        ServerWording.Use(serverConfig);

        DiskSpaceService.Logger = logger;

        _logger.LogInformation("Zooid plugin initialized");
    }

    /// <summary>
    /// Sanitizes the settings on every save from the settings page, which reaches no other server side check.
    /// </summary>
    /// <param name="incoming">The settings being saved.</param>
    /// <param name="stored">The settings already stored.</param>
    protected override void OnConfigurationSaving(PluginConfiguration incoming, PluginConfiguration stored)
    {
        ArgumentNullException.ThrowIfNull(incoming);
        ArgumentNullException.ThrowIfNull(stored);
        incoming.SanitizeValues();

        var before = LinkCacheRoot(stored);

        // A cache turned off or moved leaves its folder, which is emptied.
        if (stored.LinkCacheOn && (!incoming.LinkCacheOn || !string.Equals(before, LinkCacheRoot(incoming), StringComparison.Ordinal)))
        {
            try
            {
                Services.Links.LinkCache.WipeFolder(before);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Could not empty the link cache at {Root}", FormatUtilities.SanitizeForLog(before));
            }
        }

        // A pool turned off or moved is emptied, and set up again when next on.
        if (Services.Depots.PoolStore.SettleOnSave(incoming, stored, Path.GetDirectoryName(before) ?? string.Empty, Path.GetDirectoryName(LinkCacheRoot(incoming)) ?? string.Empty) is { } poolBefore)
        {
            try
            {
                Services.Depots.PoolStore.WipeFolder(poolBefore);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Could not empty the pool cache at {Root}", FormatUtilities.SanitizeForLog(poolBefore));
            }
        }
    }

    /// <summary>
    /// Saves from the settings page under the plugin's save lock, so the write cannot interleave with a task recording a run failure.
    /// </summary>
    /// <param name="configuration">The settings that were saved.</param>
    public override void UpdateConfiguration(BasePluginConfiguration configuration)
    {
        lock (Services.Configuration.ConfigurationSaveLock.Sync)
        {
            base.UpdateConfiguration(configuration);
        }
    }

    /// <summary>
    /// Writes the settings file whole or not at all, so a save cut short or unreadable never costs the saved settings.
    /// </summary>
    /// <param name="config">The settings to save.</param>
    public override void SaveConfiguration(PluginConfiguration config)
    {
        ArgumentNullException.ThrowIfNull(config);
        lock (_fileLock)
        {
            Services.Configuration.SettingsFile.Save(XmlSerializer, config, ConfigurationFilePath);
        }
    }

    /// <summary>Resolves the folder the link cache uses under the given settings.</summary>
    private string LinkCacheRoot(PluginConfiguration config)
        => Services.Links.LinkCache.RootFor(config.LinkCachePath, Path.Combine(ApplicationPaths.CachePath, Services.Links.LinkCache.DefaultFolder));

    /// <summary>
    /// Empties the link cache and the pool cache when the plugin is uninstalled, removing only their own files.
    /// </summary>
    public override void OnUninstalling()
    {
        foreach (var root in new[] { Path.Combine(ApplicationPaths.CachePath, Services.Links.LinkCache.DefaultFolder), LinkCacheRoot(Configuration) })
        {
            try
            {
                Services.Links.LinkCache.WipeFolder(root);
                Services.Depots.PoolStore.WipeFolder(Path.GetDirectoryName(root) ?? string.Empty);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Could not empty the link cache or the pool cache beside {Root} while uninstalling", FormatUtilities.SanitizeForLog(root));
            }
        }

        base.OnUninstalling();
    }

    /// <inheritdoc />
    public override string Name => "Zooid";

    /// <inheritdoc />
    public override Guid Id => Guid.Parse("d25d4326-c40f-450a-95d1-377254a318ac");

    /// <inheritdoc />
    public override string Description => "Sync media, metadata, and people between Jellyfin servers.";

    /// <inheritdoc />
    public override IEnumerable<PluginPageInfo> GetPages()
    {
        var ns = typeof(Plugin).Namespace;

        // The one page the menu opens. It holds every tool below in a sidebar and swaps them in place.
        yield return new PluginPageInfo
        {
            Name = "zooid",
            EmbeddedResourcePath = $"{ns}.Web.zooid.html",
            MenuSection = "server",
            DisplayName = "Zooid",
            EnableInMainMenu = true,
            MenuIcon = "sync"
        };

        yield return new PluginPageInfo
        {
            Name = "zooid.js",
            EmbeddedResourcePath = $"{ns}.Web.zooid.js"
        };

        yield return new PluginPageInfo
        {
            Name = "zooid_dashboard",
            EmbeddedResourcePath = $"{ns}.Web.zooid_dashboard.html"
        };

        yield return new PluginPageInfo
        {
            Name = "zooid_dashboard.js",
            EmbeddedResourcePath = $"{ns}.Web.zooid_dashboard.js"
        };

        // One tool per sync type, each its own page and script.
        foreach (var type in new[] { "content", "metadata", "people" })
        {
            yield return new PluginPageInfo
            {
                Name = $"zooid_{type}",
                EmbeddedResourcePath = $"{ns}.Web.zooid_{type}.html"
            };

            yield return new PluginPageInfo
            {
                Name = $"zooid_{type}.js",
                EmbeddedResourcePath = $"{ns}.Web.zooid_{type}.js"
            };
        }

        yield return new PluginPageInfo
        {
            Name = "zooid_troubleshooting",
            EmbeddedResourcePath = $"{ns}.Web.zooid_troubleshooting.html"
        };

        yield return new PluginPageInfo
        {
            Name = "zooid_troubleshooting.js",
            EmbeddedResourcePath = $"{ns}.Web.zooid_troubleshooting.js"
        };

        yield return new PluginPageInfo
        {
            Name = "zooid_queue",
            EmbeddedResourcePath = $"{ns}.Web.zooid_queue.html"
        };

        yield return new PluginPageInfo
        {
            Name = "zooid_queue.js",
            EmbeddedResourcePath = $"{ns}.Web.zooid_queue.js"
        };

        yield return new PluginPageInfo
        {
            Name = "zooid_sync_page.js",
            EmbeddedResourcePath = $"{ns}.Web.zooid_sync_page.js"
        };

        yield return new PluginPageInfo
        {
            Name = "zooid_sync_table.js",
            EmbeddedResourcePath = $"{ns}.Web.zooid_sync_table.js"
        };

        yield return new PluginPageInfo
        {
            Name = "zooid_sync_content.js",
            EmbeddedResourcePath = $"{ns}.Web.zooid_sync_content.js"
        };

        yield return new PluginPageInfo
        {
            Name = "zooid_sync_metadata.js",
            EmbeddedResourcePath = $"{ns}.Web.zooid_sync_metadata.js"
        };

        yield return new PluginPageInfo
        {
            Name = "zooid_sync_people.js",
            EmbeddedResourcePath = $"{ns}.Web.zooid_sync_people.js"
        };

        yield return new PluginPageInfo
        {
            Name = "zooid_sync_queue.js",
            EmbeddedResourcePath = $"{ns}.Web.zooid_sync_queue.js"
        };

        yield return new PluginPageInfo
        {
            Name = "zooid_connections",
            EmbeddedResourcePath = $"{ns}.Web.zooid_connections.html"
        };

        yield return new PluginPageInfo
        {
            Name = "zooid_connections.js",
            EmbeddedResourcePath = $"{ns}.Web.zooid_connections.js"
        };

        yield return new PluginPageInfo
        {
            Name = "zooid_storage",
            EmbeddedResourcePath = $"{ns}.Web.zooid_storage.html"
        };

        yield return new PluginPageInfo
        {
            Name = "zooid_storage.js",
            EmbeddedResourcePath = $"{ns}.Web.zooid_storage.js"
        };

        yield return new PluginPageInfo
        {
            Name = "zooid_statistics",
            EmbeddedResourcePath = $"{ns}.Web.zooid_statistics.html"
        };

        yield return new PluginPageInfo
        {
            Name = "zooid_statistics.js",
            EmbeddedResourcePath = $"{ns}.Web.zooid_statistics.js"
        };

        yield return new PluginPageInfo
        {
            Name = "zooid_settings",
            EmbeddedResourcePath = $"{ns}.Web.zooid_settings.html"
        };

        yield return new PluginPageInfo
        {
            Name = "zooid_settings.js",
            EmbeddedResourcePath = $"{ns}.Web.zooid_settings.js"
        };

        yield return new PluginPageInfo
        {
            Name = "zooid_shared.css",
            EmbeddedResourcePath = $"{ns}.Web.zooid_shared.css"
        };

        yield return new PluginPageInfo
        {
            Name = "zooid_shared.js",
            EmbeddedResourcePath = $"{ns}.Web.zooid_shared.js"
        };

        foreach (var page in GetSharedPages("zooid"))
        {
            yield return page;
        }
    }
}
