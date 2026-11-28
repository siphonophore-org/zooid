using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.Zooid.Models.Export;
using Jellyfin.Plugin.Zooid.Services;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.Export;

/// <summary>
/// Exports this server's users and watch history once, and imports an export from another server.
/// Nothing stays in sync after: history does not travel between servers.
/// </summary>
[PluginService(ServiceLifetime.Transient)]
public sealed class HistoryPorter
{
    private readonly ILibraryManager _library;
    private readonly IUserManager _users;
    private readonly IUserDataManager _userData;
    private readonly IPluginConfigurationManager _config;
    private readonly TimeProvider _time;
    private readonly ILogger<HistoryPorter> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="HistoryPorter"/> class.
    /// </summary>
    /// <param name="library">Lists and finds items.</param>
    /// <param name="users">Lists, finds, and makes users.</param>
    /// <param name="userData">Reads and writes each user's history.</param>
    /// <param name="config">Gives this server's name.</param>
    /// <param name="time">The clock.</param>
    /// <param name="logger">Writes log entries.</param>
    public HistoryPorter(ILibraryManager library, IUserManager users, IUserDataManager userData, IPluginConfigurationManager config, TimeProvider time, ILogger<HistoryPorter> logger)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(userData);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _library = library;
        _users = users;
        _userData = userData;
        _config = config;
        _time = time;
        _logger = logger;
    }

    /// <summary>
    /// Writes every user and their history.
    /// </summary>
    /// <returns>The export.</returns>
    public HistoryExport Export()
    {
        var items = Playable().ToList();
        var keys = items.ToDictionary(i => i.Id, KeyOf);
        var export = new HistoryExport { ServerName = _config.LocalServerName, ExportedUtc = _time.GetUtcNow().UtcDateTime };
        var libraryNames = _library.GetUserRootFolder().Children.ToDictionary(f => f.Id, f => f.Name);
        foreach (var user in _users.GetUsers())
        {
            var dto = _users.GetUserDto(user);
            var exported = new ExportedUser
            {
                Name = user.Username,
                IsAdministrator = dto.Policy?.IsAdministrator == true,
                EnableAllFolders = dto.Policy?.EnableAllFolders != false,
                LibraryNames = (dto.Policy?.EnabledFolders ?? Array.Empty<Guid>()).Select(id => libraryNames.GetValueOrDefault(id)).OfType<string>().ToList(),
                EnableDownloads = dto.Policy?.EnableContentDownloading == true,
            };

            foreach (var item in items)
            {
                var data = _userData.GetUserData(user, item);
                if (data is null || (!data.Played && data.PlaybackPositionTicks == 0 && data.PlayCount == 0 && !data.IsFavorite))
                {
                    continue;
                }

                exported.History.Add(new ExportedHistory
                {
                    Item = keys[item.Id],
                    Played = data.Played,
                    PositionTicks = data.PlaybackPositionTicks,
                    PlayCount = data.PlayCount,
                    LastPlayedUtc = data.LastPlayedDate,
                    Favorite = data.IsFavorite,
                });
            }

            export.Users.Add(exported);
        }

        return export;
    }

    /// <summary>
    /// Applies an export: makes missing users, turned off until an admin sets a password, and writes history to matching items.
    /// </summary>
    /// <param name="export">The export.</param>
    /// <param name="cancellationToken">Cancels the import.</param>
    /// <returns>What was done.</returns>
    public async Task<ImportReport> ImportAsync(HistoryExport export, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(export);
        if (export.Format != HistoryExport.CurrentFormat)
        {
            throw new InvalidOperationException("This export was written by another version of Zooid.");
        }

        var report = new ImportReport();
        var index = new ItemKeyIndex();
        foreach (var item in Playable())
        {
            index.Add(KeyOf(item), item.Id);
        }

        var unmatched = new HashSet<string>(StringComparer.Ordinal);
        foreach (var exported in export.Users.Where(u => !string.IsNullOrWhiteSpace(u.Name)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var user = _users.GetUserByName(exported.Name);
            if (user is null)
            {
                user = await _users.CreateUserAsync(exported.Name).ConfigureAwait(false);
                var policy = _users.GetUserDto(user).Policy;
                policy.IsDisabled = true;
                policy.IsAdministrator = false;
                policy.EnableAllFolders = exported.EnableAllFolders;
                policy.EnableContentDownloading = exported.EnableDownloads;
                var names = new HashSet<string>(exported.LibraryNames, StringComparer.OrdinalIgnoreCase);
                policy.EnabledFolders = _library.GetUserRootFolder().Children.Where(f => names.Contains(f.Name)).Select(f => f.Id).ToArray();
                await _users.UpdatePolicyAsync(user.Id, policy).ConfigureAwait(false);
                report.UsersCreated.Add(exported.Name);
            }
            else
            {
                report.UsersMatched.Add(exported.Name);
            }

            foreach (var entry in exported.History)
            {
                var id = index.Find(entry.Item);
                if (id is null || _library.GetItemById(id.Value) is not { } item)
                {
                    unmatched.Add(entry.Item.Name.Length > 0 ? entry.Item.Name : entry.Item.RelativePath);
                    continue;
                }

                var data = _userData.GetUserData(user, item);
                if (data is null)
                {
                    continue;
                }

                data.Played = entry.Played;
                data.PlaybackPositionTicks = entry.PositionTicks;
                data.PlayCount = Math.Max(data.PlayCount, entry.PlayCount);
                data.LastPlayedDate = entry.LastPlayedUtc ?? data.LastPlayedDate;
                data.IsFavorite = entry.Favorite || data.IsFavorite;
                _userData.SaveUserData(user, item, data, UserDataSaveReason.Import, cancellationToken);
                report.Applied++;
            }
        }

        report.Unmatched = unmatched.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        _logger.LogInformation("Imported history from {Server}: {Applied} entries, {Unmatched} items not found", FormatUtilities.SanitizeForLog(export.ServerName), report.Applied, report.Unmatched.Count);
        return report;
    }

    private IEnumerable<BaseItem> Playable() =>
        _library.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = new[] { BaseItemKind.Movie, BaseItemKind.Episode, BaseItemKind.Audio, BaseItemKind.MusicVideo, BaseItemKind.Video },
            IsVirtualItem = false,
            Recursive = true,
        });

    private ExportedItemKey KeyOf(BaseItem item)
    {
        var key = new ExportedItemKey
        {
            Kind = item.GetBaseItemKind().ToString(),
            Name = item.Name ?? string.Empty,
            ProviderIds = new Dictionary<string, string>(item.ProviderIds ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase),
        };

        if (item is Episode episode)
        {
            key.Season = episode.ParentIndexNumber;
            key.Episode = episode.IndexNumber;
            key.SeriesProviderIds = new Dictionary<string, string>(episode.Series?.ProviderIds ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);
        }

        var library = _library.GetCollectionFolders(item).FirstOrDefault();
        if (library is not null && !string.IsNullOrEmpty(item.Path))
        {
            key.Library = library.Name;
            var root = library.PhysicalLocations.FirstOrDefault(p => item.Path.StartsWith(p, StringComparison.Ordinal));
            if (root is not null)
            {
                key.RelativePath = item.Path[root.Length..].TrimStart('/', '\\').Replace('\\', '/');
            }
        }

        return key;
    }
}
