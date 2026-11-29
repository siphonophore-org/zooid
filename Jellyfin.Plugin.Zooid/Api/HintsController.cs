using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Mime;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Configuration;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.Peer;
using Jellyfin.Plugin.Zooid.Models.Queue;
using Jellyfin.Plugin.Zooid.Services.Clients;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Jellyfin.Plugin.Zooid.Services.Queue;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

using Siphonophore.Stolon;
using Jellyfin.Plugin.Zooid.Utilities;

namespace Jellyfin.Plugin.Zooid.Api;

/// <summary>
/// The operator's view of the Change queue, with what is owed to each peer, what peers sent that is not yet applied, and which peers are paused.
/// It also lets the operator discard a row and run a delivery or apply pass at once.
/// </summary>
[ApiController]
[Authorize(Policy = "RequiresElevation")]
[Route("Zooid/Hints")]
[Produces(MediaTypeNames.Application.Json)]
public class HintsController : ControllerBase
{
    /// <summary>
    /// The most rows each lane of the Change queue table lists, since the page reads it every few seconds.
    /// </summary>
    private const int LaneRows = 500;

    private readonly OutboundHintStore _outbound;
    private readonly InboundHintStore _inbound;
    private readonly OutboundHintWorker _outboundWorker;
    private readonly InboundHintWorker _inboundWorker;
    private readonly LocalChangeObserver _observer;
    private readonly IPluginConfigurationManager _configManager;
    private readonly ISourceServerClientFactory _clientFactory;
    private readonly IServerApplicationHost _applicationHost;
    private readonly IdentityStore _identity;
    private readonly VersionStore _versions;
    private readonly ILibraryManager _libraryManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="HintsController"/> class.
    /// </summary>
    /// <param name="outbound">Holds the hints owed to peers.</param>
    /// <param name="inbound">Holds the hints peers sent that are not yet applied.</param>
    /// <param name="outboundWorker">Delivers hints and knows which peers are paused.</param>
    /// <param name="inboundWorker">Applies received hints.</param>
    /// <param name="observer">Holds the local changes still gathering.</param>
    /// <param name="configManager">Reads and saves the plugin settings.</param>
    /// <param name="clientFactory">Builds the client for another server.</param>
    /// <param name="applicationHost">Gives this server's name.</param>
    /// <param name="identity">Gives this server's ID.</param>
    /// <param name="versions">Reads the stamp an object carries.</param>
    /// <param name="libraryManager">Names the items of changes still gathering.</param>
    public HintsController(
        OutboundHintStore outbound,
        InboundHintStore inbound,
        OutboundHintWorker outboundWorker,
        InboundHintWorker inboundWorker,
        LocalChangeObserver observer,
        IPluginConfigurationManager configManager,
        ISourceServerClientFactory clientFactory,
        IServerApplicationHost applicationHost,
        IdentityStore identity,
        VersionStore versions,
        ILibraryManager libraryManager)
    {
        ArgumentNullException.ThrowIfNull(outbound);
        ArgumentNullException.ThrowIfNull(inbound);
        ArgumentNullException.ThrowIfNull(outboundWorker);
        ArgumentNullException.ThrowIfNull(inboundWorker);
        ArgumentNullException.ThrowIfNull(observer);
        ArgumentNullException.ThrowIfNull(configManager);
        ArgumentNullException.ThrowIfNull(clientFactory);
        ArgumentNullException.ThrowIfNull(applicationHost);
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(versions);
        ArgumentNullException.ThrowIfNull(libraryManager);

        _libraryManager = libraryManager;
        _versions = versions;
        _outbound = outbound;
        _inbound = inbound;
        _outboundWorker = outboundWorker;
        _inboundWorker = inboundWorker;
        _observer = observer;
        _configManager = configManager;
        _clientFactory = clientFactory;
        _applicationHost = applicationHost;
        _identity = identity;
    }

    /// <summary>
    /// Checks a connected server entry against the Direction it is about to be saved with, so a server that would only fail in the queue is caught at setup.
    /// </summary>
    /// <param name="request">The saved entry's key and the Direction.</param>
    /// <param name="cancellationToken">Cancels the call to the other server.</param>
    /// <returns>What was learned about the other server, with a verdict for the Direction.</returns>
    [HttpPost("CheckPeer")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<PeerCheckResult>> CheckPeer([FromBody] TestConnectionRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = new PeerCheckResult();
        var lang = StolonTranslations.RequestLanguage(Request);
        var mode = string.Equals(request.Mode, "Sync", StringComparison.OrdinalIgnoreCase) ? ServerMode.Sync
            : string.Equals(request.Mode, "Push", StringComparison.OrdinalIgnoreCase) ? ServerMode.Push
            : ServerMode.Pull;
        var server = _configManager.Configuration.FindServer(request.ServerKey);
        if (server is null || !server.IsConfigured)
        {
            result.Message = Tr(lang, TranslationKeys.ErrorServerNotConfigured);
            return Ok(result);
        }

        SourceServerClient client;
        try
        {
            client = _clientFactory.Create(server);
        }
        catch (ArgumentException ex)
        {
            result.Message = ex.Message;
            return Ok(result);
        }

        using (client)
        {
            PeerCapabilities? capabilities;
            try
            {
                capabilities = await client.GetPeerCapabilitiesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (System.Net.Http.HttpRequestException ex) when (ex.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
            {
                result.Reachable = true;
                result.Message = Tr(lang, TranslationKeys.PeerCheckRefused, Tr(lang, TranslationKeys.AccessRefusedStatus, (int)ex.StatusCode));
                return Ok(result);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                result.Message = Tr(lang, TranslationKeys.PeerCheckUnreachable, ReasonText.Read(ReasonText.Of(ex), lang));
                return Ok(result);
            }

            result.Reachable = true;
            if (capabilities is null)
            {
                return Limited(
                    result,
                    mode,
                    Tr(lang, TranslationKeys.PeerCheckNoPluginPull),
                    Tr(lang, TranslationKeys.PeerCheckNoPluginOther));
            }

            result.HasPlugin = true;
            result.ServerId = capabilities.ServerId;
            result.ServerName = server.DisplayName;
            result.PluginVersion = capabilities.PluginVersion;
            if (!HintProtocol.Compatible(capabilities))
            {
                result.Severity = "error";
                result.Incompatible = true;
                result.Message = Tr(lang, TranslationKeys.PeerCheckIncompatible, HintProtocol.ProtocolMismatch(capabilities, _configManager.PluginVersion, lang));
                return Ok(result);
            }

            var skew = capabilities.ServerTime.HasValue ? (DateTime.UtcNow - Siphonophore.Stolon.UtcTime.AsUtc(capabilities.ServerTime.Value)).Duration() : TimeSpan.Zero;
            result.ClockSkewSeconds = (int)Math.Round(skew.TotalSeconds);
            result.Accepts = capabilities.Accepts;
            result.Severity = "ok";
            result.Headline = Tr(lang, TranslationKeys.MessageConnectionOk);
            result.Message = Tr(lang, TranslationKeys.MessageConnectionOk) + ".";
            if (mode is not ServerMode.Pull)
            {
                result.Message += " " + (capabilities.Accepts.Count == 0 ? Tr(lang, TranslationKeys.PeerCheckAcceptsNone)
                    : Tr(lang, TranslationKeys.PeerCheckAcceptsSome, JoinWords(capabilities.Accepts.Select(k => DescribeKind(k, lang)).ToList(), lang)));
            }

            if (skew > HintProtocol.ClockSkewWarning)
            {
                AppendWarning(result, " " + Tr(lang, TranslationKeys.PeerCheckClockSkew, FormatSkew(skew, lang)));
            }

            result.Details = Details(mode, capabilities, skew, lang);
            return Ok(result);
        }
    }

    /// <summary>Gets a string in a language and fills its placeholders.</summary>
    private static string Tr(string? lang, string key, params object?[] args) => StolonTranslations.Format(key, lang, args);

    /// <summary>
    /// Builds the verdict as lines with badges, covering what the other server applies and how far its clock is from this one.
    /// </summary>
    private static List<PeerCheckDetail> Details(ServerMode mode, PeerCapabilities capabilities, TimeSpan skew, string? lang)
    {
        var rows = new List<PeerCheckDetail>();
        if (mode is not ServerMode.Pull)
        {
            var kinds = Enum.GetNames<HintKind>();
            var on = kinds.Where(k => capabilities.Accepts.Contains(k, StringComparer.OrdinalIgnoreCase)).Select(k => DescribeKind(k, lang)).ToList();
            var off = kinds.Where(k => !capabilities.Accepts.Contains(k, StringComparer.OrdinalIgnoreCase)).Select(k => DescribeKind(k, lang)).ToList();
            rows.Add(new PeerCheckDetail
            {
                Title = Tr(lang, TranslationKeys.DetailApplies),
                Text = on.Count == 0 ? Tr(lang, TranslationKeys.PeerCheckAcceptsNone)
                    : off.Count == 0 ? Sentence(JoinWords(on, lang)) + "."
                    : Tr(lang, TranslationKeys.DetailAppliesSome, Sentence(JoinWords(on, lang)), JoinWords(off, lang)),
                Badge = on.Count == kinds.Length ? Tr(lang, TranslationKeys.BadgeEverything) : on.Count == 0 ? Tr(lang, TranslationKeys.BadgeNothing) : Tr(lang, TranslationKeys.BadgeCountOf, on.Count, kinds.Length),
                State = on.Count == kinds.Length ? "ok" : on.Count == 0 ? "no" : "limited"
            });
        }

        if (skew > HintProtocol.ClockSkewWarning)
        {
            rows.Add(new PeerCheckDetail
            {
                Title = Tr(lang, TranslationKeys.DetailClocks),
                Text = Tr(lang, TranslationKeys.DetailClocksText),
                Badge = Tr(lang, TranslationKeys.BadgeApart, FormatSkew(skew, lang)),
                State = "limited"
            });
        }

        return rows;
    }

    /// <summary>Capitalizes the first letter of a text.</summary>
    private static string Sentence(string words) => words.Length == 0 ? words : char.ToUpperInvariant(words[0]) + words[1..];

    /// <summary>
    /// Adds a caveat to the message. A ready link with a caveat is shown as a warning.
    /// </summary>
    private static void AppendWarning(PeerCheckResult result, string note)
    {
        if (note.Length == 0)
        {
            return;
        }

        result.Message += note;
        if (result.Severity == "ok")
        {
            result.Severity = "warn";
        }
    }

    /// <summary>
    /// Builds the answer for a server without Zooid, a warning for Pull and an error for Push and Sync.
    /// </summary>
    private static ActionResult<PeerCheckResult> Limited(PeerCheckResult result, ServerMode mode, string pullMessage, string otherMessage)
    {
        result.Severity = mode == ServerMode.Pull ? "warn" : "error";
        result.Message = mode == ServerMode.Pull ? pullMessage : otherMessage;
        return result;
    }

    /// <summary>
    /// Reads Jellyfin's title for a local item with a second line, such as the episode under its series or the year under a film.
    /// </summary>
    private static (string Title, string? Subtitle) DisplayOf(MediaBrowser.Controller.Entities.BaseItem? item, HintKind kind, string? name)
    {
        if (item is null)
        {
            return (name ?? string.Empty, null);
        }

        if (item is MediaBrowser.Controller.Entities.TV.Episode episode)
        {
            var code = ItemTitles.EpisodeCode(episode) is { } number ? number + " · " : string.Empty;
            return (episode.SeriesName ?? item.Name, code + item.Name);
        }

        if (item is MediaBrowser.Controller.Entities.TV.Season season && !string.IsNullOrEmpty(season.SeriesName))
        {
            return (season.SeriesName, item.Name);
        }

        if (kind is HintKind.People)
        {
            return (item.Name, null);
        }

        var year = item.ProductionYear?.ToString(System.Globalization.CultureInfo.InvariantCulture);

        // A title that already ends with its year does not repeat it.
        return (item.Name, year is not null && item.Name.EndsWith($"({year})", StringComparison.Ordinal) ? null : year);
    }

    /// <summary>Names a kind of hint in the reader's words.</summary>
    private static string DescribeKind(string kind, string? lang) => kind switch
    {
        "Content" => Tr(lang, TranslationKeys.KindFilesLower),
        "Metadata" => Tr(lang, TranslationKeys.KindWhatMetadata),
        "People" => Tr(lang, TranslationKeys.KindPeopleLower),
        _ => kind.ToLowerInvariant()
    };

    /// <summary>
    /// Joins words as a list in prose, with commas and a final "and".
    /// </summary>
    private static string JoinWords(List<string> words, string? lang) => words.Count switch
    {
        0 => string.Empty,
        1 => words[0],
        2 => Tr(lang, TranslationKeys.ListTwo, words[0], words[1]),
        _ => Tr(lang, TranslationKeys.ListLast, string.Join(", ", words.Take(words.Count - 1)), words[^1])
    };

    /// <summary>Formats a clock difference in minutes, or seconds when under a minute.</summary>
    private static string FormatSkew(TimeSpan skew, string? lang)
    {
        if (skew.TotalMinutes >= 1)
        {
            var minutes = (int)Math.Round(skew.TotalMinutes);
            return Tr(lang, minutes == 1 ? TranslationKeys.CountMinuteOne : TranslationKeys.CountMinuteMany, minutes);
        }

        var seconds = (int)Math.Round(skew.TotalSeconds);
        return Tr(lang, seconds == 1 ? TranslationKeys.CountSecondOne : TranslationKeys.ValueSeconds, seconds);
    }

    /// <summary>Returns the queue's counts, the state of every peer, and the local changes that matched no mapping.</summary>
    /// <returns>The counts and each peer's state.</returns>
    [HttpGet]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<HintsOverview> Get()
    {
        var config = _configManager.Configuration;
        var overview = new HintsOverview
        {
            Pending = _observer.PendingCount,
            Unmatched = _observer.UnmatchedCount,
            LastUnmatched = _observer.DescribeLastUnmatched(StolonTranslations.RequestLanguage(Request)),
            InboundCount = _inbound.Count(),
            InboundFailingCount = _inbound.CountFailing()
        };
        foreach (var (state, count) in _outbound.CountByState())
        {
            overview.OutboundCounts[state.ToString()] = count;
        }

        foreach (var peer in config.GetPushServers())
        {
            _outboundWorker.PeerStates.TryGetValue(peer.Key, out var state);
            overview.Peers.Add(new PeerHintStateDto
            {
                Key = peer.Key,
                Name = peer.DisplayName,
                LastAttempt = state?.LastAttempt,
                PausedUntil = state?.PausedUntil,
                Reason = ReasonText.Read(state?.Reason, StolonTranslations.RequestLanguage(Request)),
                Sends = state?.Accepts?.Select(k => k.ToString()).OrderBy(k => k, StringComparer.Ordinal).ToList()
            });
        }

        return Ok(overview);
    }

    /// <summary>
    /// Returns a page of the Change queue table: the changes still gathering, the hints owed to each connection, and
    /// the hints that wait to be applied here, newest activity first. Each lane lists its newest few hundred.
    /// </summary>
    /// <param name="skip">How many rows to skip.</param>
    /// <param name="take">The most rows to answer, clamped to 200.</param>
    /// <param name="search">Narrows the rows to those whose title, second line, or other server holds it, when given.</param>
    /// <param name="filter">
    /// Narrows the rows to one destination, when given: local for hints applied here, or a connection's entry key. A
    /// change still gathering goes to every connection, so it shows under each.
    /// </param>
    /// <param name="filter2">Narrows the rows to Gathering, Pending, Sent, Received, or Failed, when given.</param>
    /// <returns>A page of rows with the total count.</returns>
    [HttpGet("Rows")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<PagedResult<QueueRow>> Rows([FromQuery] int skip = 0, [FromQuery] int take = 50, [FromQuery] string? search = null, [FromQuery] string? filter = null, [FromQuery] string? filter2 = null)
    {
        take = Math.Clamp(take, 1, 200);
        skip = Math.Max(0, skip);
        IEnumerable<QueueRow> rows = AllRows();
        if (!string.IsNullOrWhiteSpace(filter) && !string.Equals(filter, "all", StringComparison.OrdinalIgnoreCase))
        {
            var local = string.Equals(filter, QueueRow.LocalDestination, StringComparison.OrdinalIgnoreCase);
            rows = rows.Where(r => string.Equals(r.Destination, filter, StringComparison.OrdinalIgnoreCase) || (!local && r.Destination.Length == 0));
        }

        if (!string.IsNullOrWhiteSpace(filter2) && !string.Equals(filter2, "all", StringComparison.OrdinalIgnoreCase))
        {
            rows = rows.Where(r => string.Equals(r.Status, filter2, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var text = search.Trim();
            rows = rows.Where(r => r.Title.Contains(text, StringComparison.OrdinalIgnoreCase)
                || (r.Subtitle?.Contains(text, StringComparison.OrdinalIgnoreCase) ?? false)
                || (r.PeerName?.Contains(text, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        var list = rows.ToList();
        return Ok(new PagedResult<QueueRow>(list.Skip(skip).Take(take).ToList(), list.Count, skip, take));
    }

    /// <summary>
    /// Builds every row of the Change queue table, newest activity first.
    /// </summary>
    /// <returns>The rows of all three lanes.</returns>
    private List<QueueRow> AllRows()
    {
        var config = _configManager.Configuration;
        var language = StolonTranslations.RequestLanguage(Request);
        var rows = new List<QueueRow>();
        var index = 0;
        foreach (var change in _observer.Gathering().Take(LaneRows))
        {
            // A file whose removal is held is gone from the library, so it is named from its path.
            var item = change.ItemId == Guid.Empty || change.RemovedPath is not null ? null : _libraryManager.GetItemById(change.ItemId);
            var name = change.Kind is HintKind.People ? item?.Name : null;
            var (title, subtitle) = change.RemovedPath is { } removedPath
                ? (System.IO.Path.GetFileNameWithoutExtension(removedPath), (string?)null)
                : DisplayOf(item, change.Kind, name);
            rows.Add(new QueueRow
            {
                Id = "Gathering:" + index++,
                Lane = "Gathering",
                Status = "Gathering",
                Kind = change.Kind,
                Title = title,
                Subtitle = subtitle,
                ItemType = change.RemovedPath is not null ? HintProtocol.ContentRemoved : item?.GetType().Name,
                ItemId = change.ItemId == Guid.Empty ? null : change.ItemId.ToString("N"),
                At = change.EditedAt,
                DueAt = change.Due,
                Recorded = change.Recorded
            });
        }

        foreach (var row in _outbound.GetRecent(LaneRows))
        {
            var item = Guid.TryParse(row.ItemId, out var itemId) ? _libraryManager.GetItemById(itemId) : null;
            var (title, subtitle) = DisplayOf(item, row.Kind, row.UserName);
            rows.Add(new QueueRow
            {
                Id = "Outbound:" + row.Id,
                Lane = "Outbound",
                RowId = row.Id,
                Status = row.State.ToString(),
                Kind = row.Kind,
                Title = string.IsNullOrEmpty(title) ? FileTitle(row.ItemPath) ?? row.Key : title,
                Subtitle = subtitle,
                ItemType = row.ItemType ?? item?.GetType().Name,
                ItemId = row.ItemId,
                Destination = row.PeerKey,
                PeerKey = row.PeerKey,
                PeerName = config.FindServer(row.PeerKey)?.DisplayName ?? row.PeerKey,
                At = row.SentAt ?? row.CreatedAt,
                NextAttempt = row.NextAttempt,
                Attempts = row.Attempts,
                LastError = ReasonText.Read(row.LastError, language),
                Recorded = row.Recorded
            });
        }

        foreach (var row in _inbound.GetRecent(LaneRows))
        {
            var origin = config.Servers.FirstOrDefault(s => string.Equals(s.Identity?.ServerId, row.OriginServerId, StringComparison.OrdinalIgnoreCase));
            rows.Add(new QueueRow
            {
                Id = "Inbound:" + row.Id,
                Lane = "Inbound",
                RowId = row.Id,
                Status = "Received",
                Kind = row.Kind,
                Title = FileTitle(row.ItemPath) ?? row.UserName ?? row.Key,
                ItemType = row.ItemType,
                OriginItemId = row.ItemId,
                Destination = QueueRow.LocalDestination,
                PeerKey = origin?.Key,
                PeerName = origin?.DisplayName ?? row.OriginServerId,
                At = row.ReceivedAt,
                NextAttempt = row.NextAttempt,
                Attempts = row.Attempts,
                LastError = ReasonText.Read(row.LastError, language),
                Recorded = row.Recorded,
                Parked = row.ParkedPath is not null
            });
        }

        return rows.OrderByDescending(r => r.At ?? DateTime.MinValue).ToList();
    }

    /// <summary>The file name of a path without its extension, or null for no path.</summary>
    /// <param name="path">The path.</param>
    /// <returns>The name, or null.</returns>
    private static string? FileTitle(string? path)
        => string.IsNullOrEmpty(path) ? null : System.IO.Path.GetFileNameWithoutExtension(path.Replace('\\', '/'));

    /// <summary>
    /// Reads the Stamp an object carries on this server, which names the server that last edited it and when.
    /// </summary>
    /// <param name="kind">The sync type the object belongs to.</param>
    /// <param name="localItemId">The item's ID on this server, for Metadata and Content.</param>
    /// <param name="name">The person's name, for people.</param>
    /// <returns>The stamp, 204 when no edit was recorded, or 400 when the IDs for the kind are missing.</returns>
    [HttpGet("Version")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public ActionResult<ObjectVersionDto> GetVersion([FromQuery] HintKind kind, [FromQuery] string? localItemId = null, [FromQuery] string? name = null)
    {
        var hasItem = Guid.TryParse(localItemId, out var itemId);
        string? key = kind switch
        {
            HintKind.Metadata or HintKind.Content when hasItem => HintProtocol.MetadataKey(itemId),
            HintKind.People when !string.IsNullOrWhiteSpace(name) => HintProtocol.PeopleKey(name),
            _ => null
        };
        if (key is null)
        {
            return BadRequest(Tr(StolonTranslations.RequestLanguage(Request), TranslationKeys.ErrorKindIdsMissing));
        }

        var version = _versions.Get(kind, key);
        if (version is null)
        {
            return NoContent();
        }

        var isThisServer = string.Equals(version.ServerId, _identity.ServerId(), StringComparison.OrdinalIgnoreCase);
        var serverName = isThisServer
            ? _applicationHost.FriendlyName
            : _configManager.Configuration.Servers.FirstOrDefault(s => string.Equals(s.PeerId, version.ServerId, StringComparison.OrdinalIgnoreCase))?.DisplayName ?? version.ServerId;
        return Ok(new ObjectVersionDto { ServerId = version.ServerId, ServerName = serverName, Timestamp = version.Timestamp, IsThisServer = isThisServer });
    }

    /// <summary>Sends every gathered local change, reads again what each peer accepts, delivers, and applies, without waiting for the workers.</summary>
    /// <param name="cancellationToken">Cancels the delivery and the apply.</param>
    /// <returns>204 once both passes ran.</returns>
    [HttpPost("Run")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<ActionResult> Run(CancellationToken cancellationToken)
    {
        _observer.Flush(DateTime.MaxValue);
        await _outboundWorker.DeliverAsync(cancellationToken, refreshCapabilities: true).ConfigureAwait(false);
        await _inboundWorker.ApplyNowAsync(cancellationToken).ConfigureAwait(false);
        return NoContent();
    }

    /// <summary>Clears the warning about local changes that matched no mapping.</summary>
    /// <returns>204 once the warning is cleared.</returns>
    [HttpDelete("Unmatched")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public ActionResult DismissUnmatched()
    {
        _observer.DismissUnmatched();
        return NoContent();
    }

    /// <summary>
    /// Tries every failed row again at once with its attempts cleared, delivering outbound rows and applying inbound ones.
    /// </summary>
    /// <param name="cancellationToken">Cancels the delivery and the apply.</param>
    /// <returns>How many rows were put back, in all and each way.</returns>
    [HttpPost("Failed/Retry")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult> RetryFailed(CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var outbound = _outbound.RetryFailed(now);
        var inbound = _inbound.RetryFailing(now);
        if (outbound > 0)
        {
            _outboundWorker.LiftPauses();
            await _outboundWorker.DeliverAsync(cancellationToken, refreshCapabilities: true).ConfigureAwait(false);
        }

        if (inbound > 0)
        {
            await _inboundWorker.ApplyNowAsync(cancellationToken).ConfigureAwait(false);
        }

        return Ok(new { Retried = outbound + inbound, Outbound = outbound, Inbound = inbound });
    }

    /// <summary>
    /// Discards every failed row, outbound and inbound. The scheduled tasks still carry the changes.
    /// </summary>
    /// <returns>How many rows were removed, in all and each way.</returns>
    [HttpDelete("Failed")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult DismissFailed()
    {
        var outbound = _outbound.DeleteFailed();
        var inbound = _inboundWorker.DismissFailing();
        return Ok(new { Removed = outbound + inbound, Outbound = outbound, Inbound = inbound });
    }

    /// <summary>Discards one outbound row.</summary>
    /// <param name="id">The ID of the outbound row.</param>
    /// <returns>204, or 404 when there is no such row.</returns>
    [HttpDelete("Outbound/{id}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult RemoveOutbound([FromRoute] long id) => _outbound.Delete(id) ? NoContent() : NotFound();

    /// <summary>Discards one inbound row.</summary>
    /// <param name="id">The ID of the inbound row.</param>
    /// <returns>204, or 404 when there is no such row.</returns>
    [HttpDelete("Inbound/{id}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult RemoveInbound([FromRoute] long id) => _inboundWorker.Dismiss(id) ? NoContent() : NotFound();
}
