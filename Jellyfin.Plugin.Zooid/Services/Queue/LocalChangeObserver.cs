using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Siphonophore.Stolon;
using Jellyfin.Plugin.Zooid.Models.Queue;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Jellyfin.Plugin.Zooid.Services.Database;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Plugins;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Zooid.Services.Queue;

/// <summary>
/// Listens for changes made on this server and raises one hint for each object once it has gone untouched for Send changes after.
/// A hand made edit is stamped the moment it is made, and a save that is the sync's own write raises nothing.
/// The events come on Jellyfin's own thread, thousands of them in a scan, so each notes what only that moment can tell and leaves the rest to this worker.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class LocalChangeObserver : StolonWorker
{
    private readonly ILibraryManager _libraryManager;
    private readonly IHttpContextAccessor _httpContext;
    private readonly IPluginConfigurationManager _configManager;
    private readonly LocalHintPublisher _publisher;
    private readonly OutboundHintWorker _worker;
    private readonly VersionStore _versions;
    private readonly ApplyGuard _guard;
    private readonly HintSuppression _suppression;
    private readonly InboundHintWorker _inboundWorker;
    private readonly IdentityStore _identity;
    private readonly ILogger<LocalChangeObserver> _logger;
    private readonly ConcurrentDictionary<string, PendingChange> _pending = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Guid, HeldRemoval> _heldRemovals = new();
    private readonly Channel<Action> _events = Channel.CreateBounded<Action>(MaxEvents);
    private readonly object _drainLock = new();
    private DateTime _lastFlush;
    private HeldLibraries? _libraries;

    /// <summary>The most events that wait at once. Past it, the thread that raises one works through them, so none is lost and memory stays capped.</summary>
    private const int MaxEvents = 10_000;

    /// <summary>How often gathered changes are checked for being due.</summary>
    private static readonly TimeSpan FlushEvery = TimeSpan.FromSeconds(1);

    /// <summary>How long the list of libraries is kept, since a scan asks about every item.</summary>
    private static readonly TimeSpan LibrariesKept = TimeSpan.FromMinutes(1);

    /// <summary>The most unmatched changes kept to check again, so mappings that miss a whole library do not hold every change made there.</summary>
    private const int MaxUnmatched = 1000;

    private readonly Links.ILinkRegistry? _links;

    private readonly ConcurrentDictionary<string, UnmatchedChange> _unmatched = new(StringComparer.Ordinal);

    /// <summary>
    /// Initializes a new instance of the <see cref="LocalChangeObserver"/> class.
    /// </summary>
    /// <param name="libraryManager">Raises the events for items added, updated, and removed.</param>
    /// <param name="httpContext">Tells an edit someone made in a request from Jellyfin's own background work.</param>
    /// <param name="configManager">Reads Send changes after and the server entries.</param>
    /// <param name="publisher">Queues a hint for each peer once a change is raised.</param>
    /// <param name="worker">Tells what each peer accepts.</param>
    /// <param name="guard">Tells a save that is the echo of an apply.</param>
    /// <param name="versions">Records the stamp of each hand made edit, even one no peer is told about.</param>
    /// <param name="suppression">Holds the objects peers declined, which are forgotten when the configuration changes.</param>
    /// <param name="inboundWorker">Wakes the hints parked for an item or person that arrives.</param>
    /// <param name="identity">Gives this server's ID.</param>
    /// <param name="logger">Writes a change that could not be recorded or raised.</param>
    /// <param name="removed">Writes down each media file that leaves the library, or null.</param>
    /// <param name="links">Names the original a converted copy stands in for, or null.</param>
    public LocalChangeObserver(
        ILibraryManager libraryManager,
        IHttpContextAccessor httpContext,
        IPluginConfigurationManager configManager,
        LocalHintPublisher publisher,
        OutboundHintWorker worker,
        ApplyGuard guard,
        VersionStore versions,
        HintSuppression suppression,
        InboundHintWorker inboundWorker,
        IdentityStore identity,
        ILogger<LocalChangeObserver> logger,
        RemovedItemsStore? removed = null,
        Links.ILinkRegistry? links = null)
        : base(logger)
    {
        ArgumentNullException.ThrowIfNull(libraryManager);
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentNullException.ThrowIfNull(configManager);
        ArgumentNullException.ThrowIfNull(publisher);
        ArgumentNullException.ThrowIfNull(worker);
        ArgumentNullException.ThrowIfNull(guard);
        ArgumentNullException.ThrowIfNull(versions);
        ArgumentNullException.ThrowIfNull(suppression);
        ArgumentNullException.ThrowIfNull(inboundWorker);
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(logger);
        _links = links;

        _removed = removed;
        _suppression = suppression;
        _inboundWorker = inboundWorker;
        _worker = worker;
        _versions = versions;
        _libraryManager = libraryManager;
        _httpContext = httpContext;
        _configManager = configManager;
        _publisher = publisher;
        _guard = guard;
        _identity = identity;
        _logger = logger;
    }

    /// <summary>Gets how many objects are waiting out Send changes after, and files whose removal is held.</summary>
    public int PendingCount => _pending.Count + _heldRemovals.Count;

    /// <summary>
    /// Gets how many objects changed here since start that no Push or Sync server mapped, so nothing was sent.
    /// Saving the configuration checks them again.
    /// </summary>
    public int UnmatchedCount => _unmatched.Count;

    /// <summary>Gets a description of the last change that matched no mapping, or null.</summary>
    public string? LastUnmatched => _unmatched.Values.OrderByDescending(u => u.At).FirstOrDefault()?.Description;

    /// <summary>
    /// Describes the last change that matched no mapping in a language.
    /// </summary>
    /// <param name="language">The language, or <c>null</c> for US English.</param>
    /// <returns>The description, or null when every change matched.</returns>
    public string? DescribeLastUnmatched(string? language)
        => _unmatched.Values.OrderByDescending(u => u.At).FirstOrDefault() is { } last
            ? HintActivityLog.Describe(last.Kind, last.ItemPath, last.Name, last.ItemPath ?? last.Name ?? string.Empty, language)
            : null;

    /// <summary>Forgets the unmatched changes once the operator has seen them and accepts them.</summary>
    public void DismissUnmatched() => _unmatched.Clear();

    /// <summary>Lists the changes still gathering, newest edit first, for the dashboard.</summary>
    /// <returns>A snapshot of the gathering changes.</returns>
    public IReadOnlyList<GatheringChange> Gathering()
        => _pending.Values.Select(c => new GatheringChange(c.Kind, c.ItemId, c.EditedAt, c.Due, c.Recorded))
            .Concat(_heldRemovals.Values.Select(r => new GatheringChange(HintKind.Content, r.ItemId, r.RemovedAt, r.Due, true, r.Path)))
            .OrderByDescending(c => c.EditedAt)
            .ToList();

    /// <summary>Gets the wait before gathered changes are checked again, or null while nothing gathers, which a new event ends.</summary>
    protected override TimeSpan? Interval => _pending.IsEmpty && _heldRemovals.IsEmpty ? null : FlushEvery;

    /// <inheritdoc />
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        _libraryManager.ItemUpdated += OnItemUpdated;
        _libraryManager.ItemAdded += OnItemAdded;
        _libraryManager.ItemRemoved += OnItemRemoved;
        if (Plugin.Instance is { } plugin)
        {
            plugin.ConfigurationChanged += OnConfigurationChanged;
        }

        _logger.LogInformation("Zooid is watching for local changes to metadata, people, and files");
        return base.StartAsync(cancellationToken);
    }

    /// <inheritdoc />
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _libraryManager.ItemUpdated -= OnItemUpdated;
        _libraryManager.ItemAdded -= OnItemAdded;
        _libraryManager.ItemRemoved -= OnItemRemoved;
        if (Plugin.Instance is { } plugin)
        {
            plugin.ConfigurationChanged -= OnConfigurationChanged;
        }

        await base.StopAsync(cancellationToken).ConfigureAwait(false);
        Flush(DateTime.MaxValue);
    }

    /// <inheritdoc />
    protected override Task RunOnceAsync(CancellationToken cancellationToken)
    {
        Drain(cancellationToken);

        // Every event wakes this worker, so the gathered changes are not read through for each one.
        var now = DateTime.UtcNow;
        if (now - _lastFlush >= FlushEvery || now < _lastFlush)
        {
            _lastFlush = now;
            Flush(now);
        }

        return Task.CompletedTask;
    }

    /// <summary>Works through the events that wait, in the order they came, so what they changed can be read.</summary>
    /// <param name="cancellationToken">Stops between two events and leaves the rest waiting.</param>
    public void Drain(CancellationToken cancellationToken = default)
    {
        lock (_drainLock)
        {
            while (!cancellationToken.IsCancellationRequested && _events.Reader.TryRead(out var work))
            {
                try
                {
                    work();
                }
                // One event that cannot be recorded must not stop the rest.
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Could not record a local change");
                }
            }
        }
    }

    /// <summary>Leaves the slow part of an event, which reads and writes the sync database, to the worker.</summary>
    private void Queue(Action work)
    {
        while (!_events.Writer.TryWrite(work))
        {
            Drain();
        }

        Wake();
    }

    /// <summary>Works through the events that wait, then raises every gathered change whose Send changes after wait has ended.</summary>
    /// <param name="utcNow">Changes due at or before this time are raised, so <see cref="DateTime.MaxValue"/> raises everything.</param>
    /// <returns>How many changes were raised.</returns>
    public int Flush(DateTime utcNow)
    {
        Drain();
        var raised = 0;
        foreach (var entry in _pending.ToArray())
        {
            // Due moves with every edit, so a change still being edited keeps gathering.
            if (entry.Value.Due > utcNow)
            {
                continue;
            }

            if (!_pending.TryRemove(entry))
            {
                continue;
            }

            try
            {
                Raise(entry.Value);
                raised++;
            }
            // One change that cannot be raised must not stop the rest of the flush.
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not raise a {Kind} hint for {Key}", entry.Value.Kind, FormatUtilities.SanitizeForLog(entry.Key));
            }
        }

        foreach (var held in _heldRemovals.ToArray())
        {
            if (held.Value.Due > utcNow || !_heldRemovals.TryRemove(held))
            {
                continue;
            }

            try
            {
                var version = new ObjectVersion { ServerId = _identity.ServerId(), Timestamp = held.Value.RemovedAt };
                _publisher.PublishContent(held.Value.ItemId, held.Value.Path, version, excludePeerKey: null, itemType: held.Value.ItemType, removed: true);
                raised++;
            }
            // One removal that cannot be announced must not stop the rest of the flush.
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not announce that {Path} left the library", FormatUtilities.SanitizeForLog(held.Value.Path));
            }
        }

        return raised;
    }

    /// <summary>
    /// Says whether an item update is a media file rewritten in place, which keeps its id, so its new file time is announced.
    /// A file announced before is announced again only when its time is newer than that announcement, and a file never announced only when its time is recent, so a first scan does not announce a whole library.
    /// </summary>
    /// <param name="item">The updated item.</param>
    /// <param name="reason">The flags Jellyfin saved the item with.</param>
    /// <param name="stamp">The stamp of the last announcement of the file, or null.</param>
    /// <param name="utcNow">The current time.</param>
    /// <returns><c>true</c> for a rewrite to announce.</returns>
    public static bool IsRewrite(BaseItem item, ItemUpdateType reason, ObjectVersion? stamp, DateTime utcNow)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!IsMediaImport(item, reason))
        {
            return false;
        }

        var fileTime = UtcTime.AsUtc(item.DateModified);
        if (fileTime == default)
        {
            return false;
        }

        return stamp is not null
            ? fileTime > UtcTime.AsUtc(stamp.Timestamp)
            : utcNow - fileTime <= HintProtocol.UnstampedRewriteWindow;
    }

    /// <summary>Says whether an update is a file import of a media file, the only kind that can be a rewrite.</summary>
    private static bool IsMediaImport(BaseItem item, ItemUpdateType reason)
        => (reason & ItemUpdateType.MetadataImport) != 0 && IsMediaFile(item);

    /// <summary>Says whether an item is a media file a peer can copy, which leaves out folders, virtual items, and any .strm.</summary>
    private static bool IsMediaFile(BaseItem item)
        => item is not Folder && !item.IsVirtualItem && !string.IsNullOrEmpty(item.Path)
            && !item.Path.EndsWith(Links.LinkPaths.Extension, StringComparison.OrdinalIgnoreCase)
            && item is MediaBrowser.Controller.Entities.Movies.Movie or MediaBrowser.Controller.Entities.TV.Episode or MediaBrowser.Controller.Entities.Audio.Audio or MediaBrowser.Controller.Entities.Video;

    /// <summary>
    /// Sorts an item update into a hand made edit, a provider's work, or nothing to announce.
    /// Only a save with the metadata edit or image update flag alone, made inside a request, is someone's edit.
    /// </summary>
    /// <param name="reason">The flags Jellyfin saved the item with.</param>
    /// <param name="inRequest">Whether the save was made while handling an HTTP request.</param>
    /// <returns>Where the change came from.</returns>
    public static ChangeOrigin Classify(ItemUpdateType reason, bool inRequest)
    {
        if (reason is ItemUpdateType.MetadataEdit or ItemUpdateType.ImageUpdate)
        {
            return inRequest ? ChangeOrigin.Edit : ChangeOrigin.Provider;
        }

        return (reason & (ItemUpdateType.MetadataEdit | ItemUpdateType.ImageUpdate | ItemUpdateType.MetadataDownload)) != 0
            ? ChangeOrigin.Provider
            : ChangeOrigin.None;
    }

    /// <summary>Notes a people or metadata change when an item is updated.</summary>
    private void OnItemUpdated(object? sender, ItemChangeEventArgs e)
    {
        try
        {
            if (e?.Item is null)
            {
                return;
            }

            var item = e.Item;
            var reason = e.UpdateReason;
            var now = DateTime.UtcNow;

            // A rewrite keeps its id, so only an import's new file time tells it changed.
            if (IsMediaImport(item, reason)
                && !WrittenFiles.WasWritten(item.Path)
                && !ProviderFills.WasFilled(item.Path, null, now))
            {
                var key = HintProtocol.MetadataKey(item.Id);
                Note(HintKind.Content, key, item.Id, now, itemPath: item.Path, when: () => IsRewrite(item, reason, _versions.Get(HintKind.Content, key), now));
            }

            var origin = Classify(reason, _httpContext.HttpContext is not null);
            if (origin == ChangeOrigin.None)
            {
                return;
            }

            var recorded = origin == ChangeOrigin.Edit;

            // A value this server's provider copied from a source is not announced back.
            if (!recorded && ProviderFills.WasFilled(item.Path, item is Person ? item.Name : null, now))
            {
                return;
            }

            if (item is Person person)
            {
                if (!string.IsNullOrWhiteSpace(person.Name))
                {
                    Note(HintKind.People, HintProtocol.PeopleKey(person.Name), person.Id, now, recorded, byHand: recorded);
                }

                return;
            }

            if (!string.IsNullOrEmpty(item.Path))
            {
                Note(HintKind.Metadata, HintProtocol.MetadataKey(item.Id), item.Id, now, recorded, item.Path, byHand: recorded);
            }
        }
        // A Jellyfin event handler must never throw into the save that raised it.
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not record a local item change");
        }
    }

    /// <summary>Wakes the hints parked for an item that arrived, and notes a new media file.</summary>
    private void OnItemAdded(object? sender, ItemChangeEventArgs e)
    {
        try
        {
            if (e?.Item is null)
            {
                return;
            }

            // A file back at the same path within the hold was replaced, not removed.
            if (_heldRemovals.TryRemove(e.Item.Id, out _))
            {
                _logger.LogDebug("{Path} is back in the library, so its removal is not announced", FormatUtilities.SanitizeForLog(e.Item.Path));
            }

            if (e.Item is Person added && !string.IsNullOrWhiteSpace(added.Name))
            {
                var parked = HintTriage.PersonParkKey(added.Name);
                Queue(() => _inboundWorker.WakeParked(parked));
            }
            else if (!string.IsNullOrEmpty(e.Item.Path))
            {
                // A hint waits for the original's name, which a converted copy answers to.
                var path = _links?.CopiedPathFor(e.Item.Path) ?? e.Item.Path;
                Queue(() => _inboundWorker.WakeParked(HintTriage.PathParkKey(path)));
            }

            if (e.Item is Folder || e.Item is Person || string.IsNullOrEmpty(e.Item.Path) || e.Item.IsVirtualItem)
            {
                return;
            }

            // A file this server downloaded while syncing is the sync's own write.
            if (WrittenFiles.WasWritten(e.Item.Path))
            {
                return;
            }

            if (!IsMediaFile(e.Item))
            {
                return;
            }

            Note(HintKind.Content, HintProtocol.MetadataKey(e.Item.Id), e.Item.Id, DateTime.UtcNow, itemPath: e.Item.Path);
        }
        // A Jellyfin event handler must never throw into the save that raised it.
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not record a local item addition");
        }
    }

    private readonly RemovedItemsStore? _removed;

    /// <summary>
    /// Writes down a media file that left the library and holds its announcement for <see cref="HintProtocol.RemovalHold"/>, so links to it move or go without waiting for a scan.
    /// The hold lets the new file of a rename or a new container reach a receiver first. It is announced even when Content is off here, since a server that only gives still has servers linking to its files.
    /// </summary>
    private void NoteMediaRemoved(BaseItem item)
    {
        if (!IsMediaFile(item))
        {
            return;
        }

        var now = DateTime.UtcNow;
        var (id, path) = (item.Id, item.Path);
        _heldRemovals[id] = new HeldRemoval(id, path, item.GetType().Name, now, now + HintProtocol.RemovalHold);
        Queue(() => _removed?.Note(id.ToString("N", System.Globalization.CultureInfo.InvariantCulture), path, now));
    }

    /// <summary>Notes a media file leaving the library.</summary>
    private void OnItemRemoved(object? sender, ItemChangeEventArgs e)
    {
        try
        {
            if (e?.Item is not null)
            {
                NoteMediaRemoved(e.Item);
            }
        }
        // A Jellyfin event handler must never throw into the save that raised it.
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not record a media file leaving the library");
        }
    }

    /// <summary>
    /// Queues a change to join those gathering for the same object, unless a sync is applying to it right now.
    /// A hand made edit is stamped at once, so a peer's older edit arriving during the wait loses to it.
    /// </summary>
    /// <param name="kind">What changed.</param>
    /// <param name="localKey">This server's key for the object.</param>
    /// <param name="itemId">The item.</param>
    /// <param name="now">When the event came.</param>
    /// <param name="recorded">Whether the change is stamped, which a provider's is not.</param>
    /// <param name="itemPath">The item's path, when the kind concerns one.</param>
    /// <param name="byHand">Whether someone made the edit, which is rare enough to stamp before the event returns.</param>
    /// <param name="when">Decides on the worker whether the change counts, or null when it does.</param>
    private void Note(HintKind kind, string localKey, Guid itemId, DateTime now, bool recorded = true, string? itemPath = null, bool byHand = false, Func<bool>? when = null)
    {
        if (_guard.IsApplying(HintProtocol.GuardKey(kind, localKey)))
        {
            return;
        }

        if (byHand)
        {
            Stamp(kind, localKey, now);
        }

        Queue(() =>
        {
            if (when is not null && !when())
            {
                return;
            }

            if (recorded && !byHand)
            {
                Stamp(kind, localKey, now);
            }

            Gather(kind, localKey, itemId, now, recorded, itemPath);
        });
    }

    private void Stamp(HintKind kind, string localKey, DateTime now)
        => _versions.Set(new ObjectVersion { Kind = kind, Key = localKey, ServerId = _identity.ServerId(), Timestamp = now });

    /// <summary>Adds a change to those gathering for the same object, where one hand made edit makes the whole hint a recorded edit.</summary>
    private void Gather(HintKind kind, string localKey, Guid itemId, DateTime now, bool recorded, string? itemPath)
    {
        // Nothing gathers for a change no peer will take.
        if (!AnyPeerAccepts(kind, itemPath, localKey))
        {
            return;
        }

        var due = now + HintProtocol.Debounce(_configManager.Configuration);
        _pending.AddOrUpdate(
            HintProtocol.GuardKey(kind, localKey),
            _ => new PendingChange(kind, localKey, itemId, now, due, recorded, now),
            (_, existing) => existing with
            {
                EditedAt = now,
                Due = due,
                Recorded = existing.Recorded || recorded,
                VersionAt = recorded || !existing.Recorded ? now : existing.VersionAt
            });
    }

    /// <summary>Forgets what peers declined and raises each unmatched change again, since a saved mapping may cover it.</summary>
    private void OnConfigurationChanged(object? sender, BasePluginConfiguration e)
    {
        _suppression.Clear();
        _libraries = null;
        if (!_unmatched.IsEmpty)
        {
            Queue(RaiseUnmatched);
        }
    }

    /// <summary>Raises each unmatched change again.</summary>
    private void RaiseUnmatched()
    {
        foreach (var entry in _unmatched.Values.ToList())
        {
            try
            {
                Raise(entry.Change);
            }
            // One change that cannot be raised must not stop the rest.
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not check an unmatched change again: {Change}", FormatUtilities.SanitizeForLog(entry.Description));
            }
        }
    }

    /// <summary>Publishes one gathered change as a hint, with the time of its last hand made edit as its stamp.</summary>
    private void Raise(PendingChange change)
    {
        _unmatched.TryRemove(HintProtocol.GuardKey(change.Kind, change.LocalKey), out _);
        var version = new ObjectVersion { ServerId = _identity.ServerId(), Timestamp = change.VersionAt };

        // A peer's newer edit applied during the wait, so this one is not announced.
        if (change.Recorded
            && _versions.Get(change.Kind, change.LocalKey) is { } current
            && !string.Equals(current.ServerId, _identity.ServerId(), StringComparison.OrdinalIgnoreCase)
            && VersionDecider.IsNewer(current, new ObjectVersion { Kind = change.Kind, Key = change.LocalKey, ServerId = version.ServerId, Timestamp = version.Timestamp }))
        {
            return;
        }

        var item = _libraryManager.GetItemById(change.ItemId);
        if (item is null)
        {
            return;
        }

        switch (change.Kind)
        {
            case HintKind.Metadata when !string.IsNullOrEmpty(item.Path):
                NoteUnmatched(_publisher.PublishMetadata(change.ItemId, item.Path, version, excludePeerKey: null, recorded: change.Recorded, itemType: item.GetType().Name), change, HintKind.Metadata, item.Path, null);
                break;

            case HintKind.People when !string.IsNullOrWhiteSpace(item.Name):
                NoteUnmatched(_publisher.PublishPeople(item.Name, change.ItemId, version, excludePeerKey: null, recorded: change.Recorded), change, HintKind.People, null, item.Name);
                break;

            case HintKind.Content when !string.IsNullOrEmpty(item.Path):
                NoteUnmatched(_publisher.PublishContent(change.ItemId, item.Path, version, excludePeerKey: null, itemType: item.GetType().Name), change, HintKind.Content, item.Path, null);
                break;
        }
    }

    /// <summary>Whether any Push or Sync server is offered or maps the object and takes its kind.</summary>
    private bool AnyPeerAccepts(HintKind kind, string? itemPath = null, string? localKey = null)
    {
        foreach (var server in _configManager.Configuration.Servers)
        {
            if (server.Pushes && server.Takes(kind) && (itemPath is null || HintMapping.Sends(server, itemPath, Libraries(itemPath)))
                && (localKey is null ? _worker.PeerAccepts(server.Key, kind) : _worker.PeerWants(server.Key, kind, itemPath, localKey)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Gets this server's libraries, read again once a minute, and within a second for a path in none of them, since its library may be new.
    /// </summary>
    private List<VirtualFolderInfo> Libraries(string itemPath)
    {
        var held = _libraries;
        var age = held is null ? TimeSpan.MaxValue : TimeSpan.FromMilliseconds(Environment.TickCount64 - held.At);
        if (held is null
            || age >= LibrariesKept
            || (age >= TimeSpan.FromSeconds(1) && !held.Folders.Any(l => (l.Locations ?? Array.Empty<string>()).Any(root => HintMapping.IsUnder(itemPath, root)))))
        {
            held = new HeldLibraries(_libraryManager.GetVirtualFolders() ?? new List<VirtualFolderInfo>(), Environment.TickCount64);
            _libraries = held;
        }

        return held.Folders;
    }

    /// <summary>Remembers a change that was queued for no peer although a peer takes its kind.</summary>
    private void NoteUnmatched(int queued, PendingChange change, HintKind kind, string? itemPath, string? name)
    {
        if (queued != 0 || !AnyPeerAccepts(kind, itemPath) || _unmatched.Count >= MaxUnmatched)
        {
            return;
        }

        var description = HintActivityLog.Describe(kind, itemPath, name, itemPath ?? name ?? string.Empty);
        _unmatched[HintProtocol.GuardKey(change.Kind, change.LocalKey)] = new UnmatchedChange(change, description, DateTime.UtcNow, kind, itemPath, name);
        _logger.LogDebug("A local change matched no mapping on any Push or Sync server: {Change}", FormatUtilities.SanitizeForLog(description));
    }

    /// <summary>The libraries as last read, with when, in milliseconds since the machine started.</summary>
    private sealed record HeldLibraries(List<VirtualFolderInfo> Folders, long At);

    /// <summary>A file that left the library, with when it left and when its removal is announced.</summary>
    private sealed record HeldRemoval(Guid ItemId, string Path, string ItemType, DateTime RemovedAt, DateTime Due);

    /// <summary>A change that matched no mapping, with its description, when it was raised, and what it concerns.</summary>
    private sealed record UnmatchedChange(PendingChange Change, string Description, DateTime At, HintKind Kind, string? ItemPath, string? Name);

    /// <summary>One object's gathering changes, with when it is due and the time its stamp carries.</summary>
    private sealed record PendingChange(HintKind Kind, string LocalKey, Guid ItemId, DateTime EditedAt, DateTime Due, bool Recorded, DateTime VersionAt);
}

/// <summary>What an item update is, as the observer sorts it.</summary>
public enum ChangeOrigin
{
    /// <summary>Nothing hints carry.</summary>
    None,

    /// <summary>A change made by hand, which travels as a recorded edit.</summary>
    Edit,

    /// <summary>A provider's work during a scan or a refresh, which travels marked and never replaces a recorded edit.</summary>
    Provider
}
