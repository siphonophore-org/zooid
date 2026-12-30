using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.Zooid.Configuration;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.History;
using Jellyfin.Plugin.Zooid.Services.Catalog;
using Jellyfin.Plugin.Zooid.Services.Clients;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Jellyfin.Plugin.Zooid.Services.Queue;
using Jellyfin.Plugin.Zooid.Utilities;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.History;

/// <summary>
/// Syncs each matched user with the user a connection offers. It reads what changed on both servers, merges it, and writes the result to whichever server lacks it. Both servers need Sync as their Direction for each other.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class HistorySync : IDisposable
{
    private readonly IPluginConfigurationManager _config;
    private readonly ISourceServerClientFactory _clients;
    private readonly IUserManager _users;
    private readonly ILibraryManager _library;
    private readonly ILocalItems _localItems;
    private readonly CatalogService _catalog;
    private readonly UserHistory _history;
    private readonly HistoryStore _store;
    private readonly ClockOffsets _clocks;
    private readonly ILogger<HistorySync> _logger;
    private readonly SemaphoreSlim _running = new(1, 1);
    private readonly ConcurrentDictionary<HistoryKey, string> _problems = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="HistorySync"/> class.
    /// </summary>
    /// <param name="config">Holds the matches.</param>
    /// <param name="clients">Builds a client for each connection.</param>
    /// <param name="users">Finds the matched users here.</param>
    /// <param name="library">Finds files by ID.</param>
    /// <param name="localItems">Finds files and links by path.</param>
    /// <param name="catalog">Lists the files of a library.</param>
    /// <param name="history">Reads and writes each user's state.</param>
    /// <param name="store">Holds the changes, agreements, and progress.</param>
    /// <param name="clocks">Says how far each connection's clock is from this one.</param>
    /// <param name="logger">Writes log entries.</param>
    public HistorySync(
        IPluginConfigurationManager config,
        ISourceServerClientFactory clients,
        IUserManager users,
        ILibraryManager library,
        ILocalItems localItems,
        CatalogService catalog,
        UserHistory history,
        HistoryStore store,
        ClockOffsets clocks,
        ILogger<HistorySync> logger)
    {
        _config = config;
        _clients = clients;
        _users = users;
        _library = library;
        _localItems = localItems;
        _catalog = catalog;
        _history = history;
        _store = store;
        _clocks = clocks;
        _logger = logger;
    }

    /// <summary>
    /// Builds the key a match is stored under.
    /// </summary>
    /// <param name="server">The connection's entry.</param>
    /// <param name="match">The match.</param>
    /// <returns>The key.</returns>
    public static HistoryKey KeyOf(SourceServer server, HistoryMatch match)
    {
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(match);
        return new HistoryKey(server.Key, Guid.Parse(match.SourceUserId), Guid.Parse(match.LocalUserId));
    }

    /// <summary>
    /// Gets why a match last failed to sync.
    /// </summary>
    /// <param name="key">The match.</param>
    /// <returns>The reason in the server's language, or null when the last sync went through.</returns>
    public string? ProblemOf(HistoryKey key) => _problems.TryGetValue(key, out var problem) ? problem : null;

    /// <summary>
    /// Syncs the matches of some connections, or of all. One that fails never stops the others.
    /// </summary>
    /// <param name="full">Whether to compare every file rather than what changed since the last sync.</param>
    /// <param name="serverKeys">The entry keys of the connections to sync, or null for all.</param>
    /// <param name="progress">Hears how far the run is, or null.</param>
    /// <param name="cancellationToken">Cancels the run.</param>
    /// <returns>How many matches failed.</returns>
    public async Task<int> RunAsync(bool full, IReadOnlyCollection<string>? serverKeys, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        await _running.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var config = _config.Configuration;
            if (!config.EnableHistorySync)
            {
                return 0;
            }

            if (full)
            {
                Tidy(config);
            }

            var work = config.Servers.Where(s => s.Syncs && (serverKeys is null || serverKeys.Contains(s.Key)))
                .SelectMany(s => s.HistoryMatches.Select(m => (Server: s, Match: m))).ToList();
            var failed = 0;
            for (var i = 0; i < work.Count; i++)
            {
                failed += await TrySyncAsync(work[i].Server, work[i].Match, full, cancellationToken).ConfigureAwait(false) ? 0 : 1;
                progress?.Report(100.0 * (i + 1) / work.Count);
            }

            return failed;
        }
        finally
        {
            _running.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose() => _running.Dispose();

    private void Tidy(PluginConfiguration config)
    {
        var matches = config.Servers.SelectMany(s => s.HistoryMatches.Select(m => KeyOf(s, m))).ToHashSet();
        _store.Keep(matches, matches.Select(k => k.LocalUserId).Concat(config.Servers.SelectMany(s => s.HistoryUserIds).Select(Guid.Parse)).ToHashSet());
        foreach (var gone in _problems.Keys.Where(k => !matches.Contains(k)))
        {
            _problems.TryRemove(gone, out _);
        }
    }

    private async Task<bool> TrySyncAsync(SourceServer server, HistoryMatch match, bool full, CancellationToken cancellationToken)
    {
        var key = KeyOf(server, match);
        var name = FormatUtilities.SanitizeForLog(server.DisplayName);
        try
        {
            if (_users.GetUserById(key.LocalUserId) is not { } user)
            {
                _problems[key] = ServerWording.Get(TranslationKeys.HistoryUserGone);
                return false;
            }

            using var client = _clients.Create(server);
            var pass = new Pass(server, key, user, client);
            var synced = await SyncAsync(pass, full, cancellationToken).ConfigureAwait(false);
            if (!synced)
            {
                // The next sync starts over, since changes made while the match waited were never listed.
                _store.SetProgress(key, null);
                _problems[key] = ServerWording.Get(pass.Refused ? TranslationKeys.HistoryNeedsSync : TranslationKeys.HistoryUserNotOffered);
                _logger.LogDebug("'{Server}' does not sync a user matched for history, so that match waits", name);
                return false;
            }

            _problems.TryRemove(key, out _);
            _logger.LogDebug("Synced history with '{Server}': {Here} files written here and {There} there", name, pass.WrittenHere, pass.WrittenThere);
            return true;
        }
        // One match that fails must not stop the rest.
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _problems[key] = ex is HttpRequestException && !ex.IsUnreachable(cancellationToken) ? ex.Message : ServerWording.Get(TranslationKeys.HistoryUnreachable);
            _logger.LogWarning(ex, "Could not sync history with '{Server}', so it is tried again", name);
            return false;
        }
    }

    /// <summary>Syncs one match, and returns false when the connection does not offer its user, or its Direction is not Sync.</summary>
    private async Task<bool> SyncAsync(Pass pass, bool full, CancellationToken cancellationToken)
    {
        // Asked about no files, the connection still says whether it offers the user and syncs history.
        if (await pass.Client.ReadHistoryAsync(new HistoryQuery { UserId = pass.SourceUser, Paths = new List<string>() }, cancellationToken).ConfigureAwait(false) is not { } first)
        {
            return false;
        }

        if (!first.TakesChanges)
        {
            pass.Refused = true;
            return false;
        }

        var before = _store.LastChange();
        var progress = _store.Progress(pass.Key);
        var seen = new HashSet<Guid>();
        long sourceChange;
        // A number below 0 stands for a side that was never read, so every file is compared.
        if (full || progress is not { Source: >= 0, Local: >= 0 } from)
        {
            if (await ReadAllAsync(pass, seen, cancellationToken).ConfigureAwait(false) is not { } read
                || !await AskAboutAsync(pass, Unseen(pass, seen), cancellationToken).ConfigureAwait(false))
            {
                return false;
            }

            sourceChange = read;
        }
        else
        {
            var more = true;
            sourceChange = from.Source;
            while (more)
            {
                if (await pass.Client.ReadHistoryAsync(new HistoryQuery { UserId = pass.SourceUser, Since = sourceChange }, cancellationToken).ConfigureAwait(false) is not { } answer)
                {
                    return false;
                }

                // A lower number means the connection started its numbering over, so every file is compared.
                if (answer.LastChange < sourceChange)
                {
                    return await SyncAsync(pass, true, cancellationToken).ConfigureAwait(false);
                }

                if (!await SettleAsync(pass, answer.Items, seen, cancellationToken).ConfigureAwait(false))
                {
                    return false;
                }

                sourceChange = answer.LastChange;
                more = answer.More;
            }

            if (!await AskAboutAsync(pass, ChangedHere(pass, from.Local, seen), cancellationToken).ConfigureAwait(false))
            {
                return false;
            }
        }

        _store.SetProgress(pass.Key, (sourceChange, before));
        return true;
    }

    /// <summary>Reads everything the offered user has touched, and returns the newest change that covers, or null when the user is not offered.</summary>
    private async Task<long?> ReadAllAsync(Pass pass, HashSet<Guid> seen, CancellationToken cancellationToken)
    {
        long? first = null;
        int? start = 0;
        while (start is { } index)
        {
            if (await pass.Client.ReadHistoryAsync(new HistoryQuery { UserId = pass.SourceUser, StartIndex = index }, cancellationToken).ConfigureAwait(false) is not { } page
                || !await SettleAsync(pass, page.Items, seen, cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            first ??= page.LastChange;
            start = page.NextStartIndex > index ? page.NextStartIndex : null;
        }

        return first;
    }

    /// <summary>
    /// Lists the files here the connection did not mention: those the user touched, and those the two agreed on before.
    /// </summary>
    private IEnumerable<BaseItem> Unseen(Pass pass, HashSet<Guid> seen)
    {
        var libraries = pass.Server.GetEnabledLibraryMappings().Select(m => Guid.TryParse(m.LocalLibraryId, out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty).Distinct().ToList();
        var start = 0;
        var more = true;
        while (more)
        {
            var files = _catalog.Files(libraries, start, HistoryQuery.MaxItems);
            start += files.Count;
            more = files.Count == HistoryQuery.MaxItems;
            foreach (var file in _history.Touched(pass.User, files).Where(f => !seen.Contains(f.Id)))
            {
                seen.Add(file.Id);
                yield return file;
            }
        }

        foreach (var file in _store.LocalItems(pass.Key).Where(seen.Add).Select(id => _library.GetItemById(id)).OfType<BaseItem>())
        {
            yield return file;
        }
    }

    private IEnumerable<BaseItem> ChangedHere(Pass pass, long since, HashSet<Guid> seen)
    {
        IReadOnlyList<(long Number, Guid ItemId)> changes;
        do
        {
            changes = _store.ChangesSince(pass.User.Id, since, pass.Server.Key, HistoryQuery.MaxItems);
            foreach (var (number, itemId) in changes)
            {
                since = number;
                if (seen.Add(itemId) && _library.GetItemById(itemId) is { } item)
                {
                    yield return item;
                }
            }
        }
        while (changes.Count == HistoryQuery.MaxItems);
    }

    /// <summary>Asks the connection what it holds for some files here, and settles each it has.</summary>
    private async Task<bool> AskAboutAsync(Pass pass, IEnumerable<BaseItem> files, CancellationToken cancellationToken)
    {
        foreach (var paths in files.SelectMany(f => HistoryPaths.There(pass.Server, _history.PathOf(f))).Chunk(HistoryQuery.MaxItems))
        {
            var page = await pass.Client.ReadHistoryAsync(new HistoryQuery { UserId = pass.SourceUser, Paths = paths.ToList() }, cancellationToken).ConfigureAwait(false);
            if (page is null || !await SettleAsync(pass, page.Items, new HashSet<Guid>(), cancellationToken).ConfigureAwait(false))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Settles each file with the one here, writes there first, and writes here only what the connection took.</summary>
    private async Task<bool> SettleAsync(Pass pass, List<HistoryEntry> entries, HashSet<Guid> seen, CancellationToken cancellationToken)
    {
        var open = new List<Merged>();
        foreach (var entry in entries)
        {
            if (FindHere(pass, entry) is { } item)
            {
                seen.Add(item.Id);
                open.Add(MergeOne(pass, entry, item));
            }
        }

        // A file that changed there between the read and the write is merged once more with what it holds then.
        for (var attempt = 0; attempt < 2 && open.Count > 0; attempt++)
        {
            foreach (var done in open.Where(m => HistoryMerge.Same(m.Result, m.There)))
            {
                WriteHere(pass, done);
            }

            var proposals = open.Where(m => !HistoryMerge.Same(m.Result, m.There)).ToDictionary(m => m.Entry.ItemId, StringComparer.OrdinalIgnoreCase);
            open.Clear();
            if (proposals.Count == 0)
            {
                break;
            }

            var request = new HistoryProposals
            {
                UserId = pass.SourceUser,
                Items = proposals.Values.Select(m => new HistoryProposal { ItemId = m.Entry.ItemId, Expected = m.There, Proposed = m.Result, ChangedAt = Shift(pass, _store.ChangedAt(pass.User.Id, m.Item.Id), 1) }).ToList()
            };
            if (await pass.Client.ApplyHistoryAsync(request, cancellationToken).ConfigureAwait(false) is not { } results)
            {
                return false;
            }

            foreach (var result in results)
            {
                if (!proposals.TryGetValue(result.ItemId, out var merged))
                {
                    continue;
                }

                if (result.Applied)
                {
                    pass.WrittenThere++;
                    WriteHere(pass, merged);
                }
                else if (result.Current is { } current)
                {
                    current.ItemId = merged.Entry.ItemId;
                    open.Add(MergeOne(pass, current, merged.Item));
                }
            }
        }

        return true;
    }

    private BaseItem? FindHere(Pass pass, HistoryEntry entry)
    {
        if (!Guid.TryParse(entry.ItemId, out var id) || entry.State is null)
        {
            return null;
        }

        // Jellyfin keeps a user's state on the item it holds in memory, so a write to the copy a path lookup gives would not show.
        var here = HistoryPaths.Here(pass.Server, entry.Path).Select(p => _localItems.FindByPath(p, false)).FirstOrDefault(i => i is not null)?.Id
            ?? _store.Find(pass.Key, id, true)?.LocalItemId;
        return here is { } itemId ? _library.GetItemById(itemId) : null;
    }

    private Merged MergeOne(Pass pass, HistoryEntry entry, BaseItem item)
    {
        var here = _history.Read(pass.User, item);
        var agreed = _store.Find(pass.Key, item.Id, false);
        var (hereAt, thereAt) = (_store.ChangedAt(pass.User.Id, item.Id), Shift(pass, entry.ChangedAt, -1));
        return new Merged(entry, item, here, entry.State, HistoryMerge.Merge(agreed?.State, agreed?.SyncedAt, here, hereAt, entry.State, thereAt));
    }

    private void WriteHere(Pass pass, Merged merged)
    {
        // A state that changed here since it was read is left for the next sync, which its change brings on.
        if (!HistoryMerge.Same(_history.Read(pass.User, merged.Item), merged.Here))
        {
            return;
        }

        if (!HistoryMerge.Same(merged.Result, merged.Here))
        {
            if (!_history.Write(pass.User, merged.Item, merged.Result, Shift(pass, merged.Entry.ChangedAt, -1), pass.Server.Key))
            {
                return;
            }

            pass.WrittenHere++;
        }

        _store.Save(new HistoryRecord(pass.Key, Guid.Parse(merged.Entry.ItemId), merged.Item.Id, ItemTitles.LineOf(merged.Item), merged.Result, DateTime.UtcNow));
    }

    /// <summary>Moves a time between this server's clock and the connection's, 1 for theirs and -1 for ours.</summary>
    private DateTime? Shift(Pass pass, DateTime? time, int direction)
        => time is { } at ? UtcTime.AsUtc(at).AddSeconds(direction * _clocks.Offset(pass.Server.PeerId)) : null;

    /// <summary>One file on both servers: what each holds, and what both should hold.</summary>
    private sealed record Merged(HistoryEntry Entry, BaseItem Item, HistoryState Here, HistoryState There, HistoryState Result);

    private sealed class Pass(SourceServer server, HistoryKey key, User user, SourceServerClient client)
    {
        public SourceServer Server { get; } = server;

        public HistoryKey Key { get; } = key;

        public User User { get; } = user;

        public SourceServerClient Client { get; } = client;

        public string SourceUser { get; } = key.SourceUserId.ToString("N");

        // Whether the connection said its Direction is not Sync.
        public bool Refused { get; set; }

        public int WrittenHere { get; set; }

        public int WrittenThere { get; set; }
    }
}
