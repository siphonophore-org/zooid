using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Configuration;
using Jellyfin.Plugin.Zooid.Models.ContentSync;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using Jellyfin.Plugin.Zooid.Services.Database;
using Jellyfin.Plugin.Zooid.Services.Queue;
using Jellyfin.Plugin.Zooid.Utilities;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.ContentSync;

/// <summary>
/// Records a copied file a user deleted here by hand, so no connection brings it back on its own.
/// A whole title folder that is gone is recorded as the title, so a re-encode of it stays away too.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class HandDeletionObserver : IHostedService
{
    private readonly ILibraryManager _library;
    private readonly IPluginConfigurationManager _config;
    private readonly HandDeletionStore _deletions;
    private readonly Links.ILinkRegistry? _links;
    private readonly ILogger<HandDeletionObserver> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="HandDeletionObserver"/> class.
    /// </summary>
    /// <param name="library">Raises an event when an item leaves the library.</param>
    /// <param name="config">Reads the library mappings.</param>
    /// <param name="deletions">Keeps the hand deletions.</param>
    /// <param name="logger">Writes log entries.</param>
    /// <param name="links">Names the original a converted copy stands in for, or null when nothing is converted.</param>
    public HandDeletionObserver(ILibraryManager library, IPluginConfigurationManager config, HandDeletionStore deletions, ILogger<HandDeletionObserver> logger, Links.ILinkRegistry? links = null)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(deletions);
        ArgumentNullException.ThrowIfNull(logger);
        _library = library;
        _config = config;
        _deletions = deletions;
        _logger = logger;
        _links = links;
    }

    /// <summary>
    /// Gets the key a hand deletion is kept under for a path: the path under the mapping's root it sits in, with forward slashes.
    /// </summary>
    /// <param name="root">The mapping's root.</param>
    /// <param name="path">The deleted file or folder.</param>
    /// <returns>The key, or null when the path is not under the root.</returns>
    public static string? KeyOf(string root, string path)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(path);
        return PathUtilities.RelativeTo(root, path, StringComparison.OrdinalIgnoreCase) is { Length: > 0 } key ? key : null;
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _library.ItemRemoved += OnItemRemoved;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        _library.ItemRemoved -= OnItemRemoved;
        return Task.CompletedTask;
    }

    /// <summary>
    /// Records one removal when it was a copied file a user deleted.
    /// </summary>
    /// <param name="path">The removed file's path.</param>
    public void Note(string? path)
    {
        if (string.IsNullOrEmpty(path) || WrittenFiles.WasRemoved(path) || File.Exists(path))
        {
            return;
        }

        // A converted copy is noted under its original's name, which is the one a source offers.
        path = _links?.CopiedPathFor(path) ?? path;
        foreach (var mapping in _config.Configuration.GetPullServers().SelectMany(s => s.GetEnabledLibraryMappings()).Where(m => m.StorageMode == StorageMode.Copy))
        {
            foreach (var root in mapping.LocalRoots())
            {
                var key = KeyOf(root, path);
                if (key is null)
                {
                    continue;
                }

                var title = PathPlacement.TitleFolder(root, path);
                var whole = title is not null && !Directory.Exists(Path.Combine(root, title));
                _deletions.Record(root, whole ? title! : key);
                _logger.LogInformation("Noted {Path} as deleted here by hand, so no connection brings it back", FormatUtilities.SanitizeForLog(whole ? title : key));
                return;
            }
        }
    }

    private void OnItemRemoved(object? sender, ItemChangeEventArgs e)
    {
        try
        {
            if (e?.Item is BaseItem item && !item.IsFolder)
            {
                Note(item.Path);
            }
        }
        // A Jellyfin event handler must never throw into the change that raised it.
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not record a file deleted by hand");
        }
    }
}
