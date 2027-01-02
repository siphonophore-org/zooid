using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Configuration;
using Jellyfin.Plugin.Zooid.Models.Conversion;
using Jellyfin.Plugin.Zooid.Services.Conversion;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.Links;
using Jellyfin.Plugin.Zooid.Models.Sources;
using Jellyfin.Plugin.Zooid.Models.Peer;
using Jellyfin.Plugin.Zooid.Services.Clients;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Jellyfin.Plugin.Zooid.Services.Depots;
using Jellyfin.Plugin.Zooid.Services.Sources;
using Jellyfin.Plugin.Zooid.Models.Depots;
using Siphonophore.Stolon;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Jellyfin.Plugin.Zooid.Utilities;

namespace Jellyfin.Plugin.Zooid.Services.Links;

/// <summary>
/// Asks the source whether a user here may play one of this server's links before Jellyfin starts on
/// it, so a refusal shows when they press play. When the link's own server is down, full, slow, or
/// refuses, the other pull servers that map the same folder are asked, and the highest ranked that allows it is used.
/// Once any of those servers has rated this one other than Medium, or a holder keeps the file in its pool cache, all of them
/// are asked and <see cref="SourceDecisionEngine"/> picks, holders included.
/// </summary>
[PluginService(ServiceLifetime.Singleton, ServiceType = typeof(ILinkAccess))]
public sealed class LinkAccess : ILinkAccess
{
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(15);

    private readonly IPluginConfigurationManager _configManager;
    private readonly ISourceServerClientFactory _clientFactory;
    private readonly ILogger<LinkAccess> _logger;
    private readonly LinkHealth _health;
    private readonly TimeSpan _hedge;
    private readonly ConcurrentDictionary<string, ReaderRating> _ratings = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, bool> _compatible = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Initializes a new instance of the <see cref="LinkAccess"/> class.
    /// </summary>
    /// <param name="configManager">Reads the plugin configuration.</param>
    /// <param name="clientFactory">Builds clients for other servers.</param>
    /// <param name="logger">Writes log entries.</param>
    /// <param name="health">Remembers which servers did not answer.</param>
    /// <param name="grants">The plays in progress, or null to apply no limits of this server.</param>
    /// <param name="holdings">What each connection keeps in its pool cache, or null to use no holders.</param>
    public LinkAccess(IPluginConfigurationManager configManager, ISourceServerClientFactory clientFactory, ILogger<LinkAccess> logger, LinkHealth health, LinkGrants? grants = null, HoldingsBook? holdings = null)
        : this(configManager, clientFactory, logger, health, Hedge)
    {
        Grants = grants;
        Holdings = holdings;
    }

    /// <summary>
    /// Gets or sets what each connection keeps in its pool cache, which makes holders of a link's file stand-ins for a play.
    /// With none given, no holder is used.
    /// </summary>
    public HoldingsBook? Holdings { get; set; }

    /// <summary>
    /// Gets or sets the plays in progress here, which say how many links this server is streaming
    /// from each server. With none given, this server's own limits are not applied.
    /// </summary>
    public LinkGrants? Grants { get; set; }

    /// <summary>
    /// Initializes a new instance of the <see cref="LinkAccess"/> class.
    /// </summary>
    /// <param name="configManager">Reads the plugin configuration.</param>
    /// <param name="clientFactory">Builds clients for other servers.</param>
    /// <param name="logger">Writes log entries.</param>
    /// <param name="health">Remembers which servers did not answer.</param>
    /// <param name="hedge">How long the link's own server has before others are asked.</param>
    public LinkAccess(IPluginConfigurationManager configManager, ISourceServerClientFactory clientFactory, ILogger<LinkAccess> logger, LinkHealth health, TimeSpan hedge)
    {
        ArgumentNullException.ThrowIfNull(configManager);
        ArgumentNullException.ThrowIfNull(clientFactory);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(health);
        _configManager = configManager;
        _clientFactory = clientFactory;
        _logger = logger;
        _health = health;
        _hedge = hedge;
    }

    /// <summary>
    /// How long the link's own server has to answer before the others are asked alongside it.
    /// </summary>
    public static TimeSpan Hedge { get; } = TimeSpan.FromSeconds(2);

    /// <summary>The configured entry a link streams from, when it is still configured and on.</summary>
    /// <param name="link">The link whose server entry is looked up.</param>
    /// <returns>The server entry, or null.</returns>
    public SourceServer? ServerFor(LinkEntry link)
    {
        ArgumentNullException.ThrowIfNull(link);
        var server = _configManager.Configuration.FindServer(link.ServerKey);
        return server is { IsEnabled: true, IsConfigured: true } ? server : null;
    }

    /// <inheritdoc />
    public bool AllowsCompatibility(string serverKey)
        => serverKey is not null && _compatible.TryGetValue(serverKey, out var allowed) && allowed;

    /// <inheritdoc />
    public Task<LinkChoice> ChooseAsync(LinkEntry link, Guid? userId, IReadOnlyCollection<string>? skip, CancellationToken cancellationToken)
        => ChooseRouteAsync(link, userId, false, skip, cancellationToken);

    /// <inheritdoc />
    public Task<LinkChoice> ChooseForDownloadAsync(LinkEntry link, Guid userId, IReadOnlyCollection<string>? skip, CancellationToken cancellationToken)
        => ChooseRouteAsync(link, userId, true, skip, cancellationToken);

    /// <summary>Asks the link's own server, then the others that hold the same file, until one allows the play or download.</summary>
    private async Task<LinkChoice> ChooseRouteAsync(LinkEntry link, Guid? userId, bool download, IReadOnlyCollection<string>? skip, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(link);
        var config = _configManager.Configuration;
        string? firstRefusal = null;
        var primary = ServerFor(link);
        var primaryPassedOver = false;
        Task<LinkStreamCheckResponse>? primaryAsk = null;
        LinkStreamCheckResponse? busyPrimary = null;

        var streaming = Grants?.Streaming(null, link.LinkId, userId, link.IsSong) ?? 0;

        // This server's own limit on links streamed at once comes first.
        if (config.LinkMaxStreamsTotal > 0 && streaming >= config.LinkMaxStreamsTotal)
        {
            return new LinkChoice(null, ReasonText.Of(TranslationKeys.LinkAtMostHere, streaming));
        }

        // While every server rates this one Medium and nobody holds the file, rank and room decide as they always have.
        var holders = HoldersFor(link, primary, userId, download, skip);
        if (holders.Count > 0 || LinkFallback.Alternates(config, link).Select(a => a.Server).Prepend(primary).Any(s => s is not null && RatingOf(s) != ReaderRating.Medium))
        {
            return await ChooseRatedAsync(link, primary, holders, userId, download, skip, cancellationToken).ConfigureAwait(false);
        }

        if (primary is null)
        {
            firstRefusal = ReasonText.Of(TranslationKeys.LinkServerGone);
        }
        else if (!Skipped(primary) && Full(primary))
        {
            firstRefusal = ReasonText.Of(TranslationKeys.LinkAtMostFrom, Taking(primary), primary.DisplayName);
        }
        else if (!Skipped(primary))
        {
            // A server that just failed to answer is asked last.
            if (_health.IsDown(primary.Key))
            {
                primaryPassedOver = true;
                firstRefusal = ReasonText.Of(TranslationKeys.LinkUnreachable, primary.DisplayName);
            }
            else
            {
                primaryAsk = AskAsync(primary, link.LinkId, null, userId, download, cancellationToken);
                if (await Task.WhenAny(primaryAsk, Task.Delay(_hedge, cancellationToken)).ConfigureAwait(false) == primaryAsk)
                {
                    var answer = await primaryAsk.ConfigureAwait(false);
                    if (answer.Allowed && Idle(primary, answer))
                    {
                        return new LinkChoice(LinkFallback.PrimaryOf(link), null);
                    }

                    // An allowed but busy server yields to one with more room.
                    if (answer.Allowed)
                    {
                        busyPrimary = answer;
                    }
                    else
                    {
                        firstRefusal = answer.Reason;
                    }

                    primaryAsk = null;
                }
            }
        }

        var alsoTried = new List<string>();
        var alternates = LinkFallback.Alternates(config, link).Where(a => !Skipped(a.Server)).ToList();
        var asks = alternates.Select(a => _health.IsDown(a.Server.Key)
            ? Task.FromResult(new LinkStreamCheckResponse { Reason = ReasonText.Of(TranslationKeys.LinkUnreachable, a.Server.DisplayName) })
            : Full(a.Server)
                ? Task.FromResult(new LinkStreamCheckResponse { Reason = ReasonText.Of(TranslationKeys.LinkAtMostFrom, Taking(a.Server), a.Server.DisplayName) })
                : AskAlternateAsync(a, link, userId, download, cancellationToken)).ToList();

        // The first idle server takes the play, else one with strictly more room.
        if (busyPrimary is not null)
        {
            var options = new Dictionary<SourceOption, LinkRoute>(ReferenceEqualityComparer.Instance)
            {
                [OptionOf(primary!, busyPrimary, true, Math.Max(1, Room(primary!, busyPrimary)))] = LinkFallback.PrimaryOf(link)
            };
            for (var i = 0; i < alternates.Count; i++)
            {
                var answer = await asks[i].ConfigureAwait(false);
                if (answer.Allowed)
                {
                    options[OptionOf(alternates[i].Server, answer, false, Room(alternates[i].Server, answer))] = new LinkRoute(alternates[i].Server.Key, answer.ItemId!);
                }
            }

            var best = SourceDecisionEngine.Order(options.Keys, new SourceNeed(!download))[0];
            if (!best.IsOwnServer)
            {
                _logger.LogDebug("Playing the link {Path} from a server with more time for it than '{Primary}'", FormatUtilities.SanitizeForLog(link.LinkPath), primary!.DisplayName);
                return new LinkChoice(options[best], null);
            }

            return new LinkChoice(LinkFallback.PrimaryOf(link), null);
        }

        var standIn = FirstAllowedAsync();

        // A link's own server still answering wins if it allows the play first.
        if (primaryAsk is not null)
        {
            if (await Task.WhenAny(primaryAsk, standIn).ConfigureAwait(false) == primaryAsk || (await standIn.ConfigureAwait(false)) is null)
            {
                var answer = await primaryAsk.ConfigureAwait(false);
                if (answer.Allowed)
                {
                    return new LinkChoice(LinkFallback.PrimaryOf(link), null);
                }

                firstRefusal = answer.Reason;
            }
            else
            {
                firstRefusal = ReasonText.Of(TranslationKeys.LinkSlow, primary!.DisplayName);
            }
        }

        if (await standIn.ConfigureAwait(false) is { } found)
        {
            _logger.LogDebug(
                "Playing the link {Path} from '{Server}' instead: {Reason}",
                FormatUtilities.SanitizeForLog(link.LinkPath),
                found.Server.DisplayName,
                FormatUtilities.SanitizeForLog(ReasonText.English(firstRefusal ?? ReasonText.Of(TranslationKeys.LinkServerFailed)), 300));
            return new LinkChoice(found.Route, null);
        }

        for (var i = 0; i < alternates.Count; i++)
        {
            var answer = await asks[i].ConfigureAwait(false);
            _logger.LogDebug("'{Server}' cannot stand in for the link {Path}: {Reason}", FormatUtilities.SanitizeForLog(alternates[i].Server.DisplayName), FormatUtilities.SanitizeForLog(link.LinkPath), FormatUtilities.SanitizeForLog(ReasonText.English(answer.Reason), 300));
            alsoTried.Add(alternates[i].Server.DisplayName);
            firstRefusal ??= answer.Reason;
        }

        // Nobody else can play it, so the server passed over is asked after all.
        if (primaryPassedOver)
        {
            var answer = await AskAsync(primary!, link.LinkId, null, userId, download, cancellationToken).ConfigureAwait(false);
            if (answer.Allowed)
            {
                return new LinkChoice(LinkFallback.PrimaryOf(link), null);
            }

            firstRefusal = answer.Reason;
        }

        var refusal = firstRefusal ?? ReasonText.Of(TranslationKeys.LinkServerFailed);
        return new LinkChoice(null, alsoTried.Count == 0 ? refusal : ReasonText.Of(TranslationKeys.LinkAlsoTried, refusal, string.Join(", ", alsoTried)));

        bool Skipped(SourceServer server) => skip?.Contains(server.Key, StringComparer.OrdinalIgnoreCase) == true;

        int Taking(SourceServer server) => Grants?.Streaming(server.Key, link.LinkId, userId, link.IsSong) ?? 0;

        bool Full(SourceServer server) => server.LinkTakeMaxStreams > 0 && Taking(server) >= server.LinkTakeMaxStreams;

        bool Idle(SourceServer server, LinkStreamCheckResponse answer) => answer.StreamsInUse <= 0 && (answer.Load?.Total ?? 0) == 0 && !TooSlow(answer) && Taking(server) == 0;

        // Returns the streams free between the two servers, with no limit as the most.
        long Room(SourceServer server, LinkStreamCheckResponse answer)
        {
            var theirs = (answer.StreamLimit > 0 ? answer.StreamLimit : int.MaxValue) - (long)Math.Max(0, answer.StreamsInUse);
            var mine = (server.LinkTakeMaxStreams > 0 ? server.LinkTakeMaxStreams : int.MaxValue) - (long)Taking(server);
            return Math.Min(theirs, mine);
        }

        // Returns the first idle server that allows the play, else the best of the busy ones.
        async Task<(SourceServer Server, LinkRoute Route)?> FirstAllowedAsync()
        {
            var busy = new Dictionary<SourceOption, (SourceServer Server, LinkRoute Route)>(ReferenceEqualityComparer.Instance);
            for (var i = 0; i < alternates.Count; i++)
            {
                var answer = await asks[i].ConfigureAwait(false);
                if (!answer.Allowed)
                {
                    continue;
                }

                var found = (alternates[i].Server, new LinkRoute(alternates[i].Server.Key, answer.ItemId!));
                if (Idle(alternates[i].Server, answer))
                {
                    return found;
                }

                busy[OptionOf(alternates[i].Server, answer, false, Math.Max(1, Room(alternates[i].Server, answer)))] = found;
            }

            return busy.Count == 0 ? null : busy[SourceDecisionEngine.Order(busy.Keys, new SourceNeed(!download))[0]];
        }
    }

    /// <summary>
    /// The connections that keep a link's file in their pool cache, for a user's play. A download, the media probe, and a
    /// link whose own server is gone use no holder, since only the link's own server can vouch for the file.
    /// </summary>
    private IReadOnlyList<PoolHolder> HoldersFor(LinkEntry link, SourceServer? primary, Guid? userId, bool download, IReadOnlyCollection<string>? skip)
    {
        if (Holdings is null || primary is null || userId is null || download)
        {
            return Array.Empty<PoolHolder>();
        }

        return Holdings.Holders(primary.PeerId, link.LinkId, link.Size)
            .Where(h => skip?.Contains(h.Server.Key, StringComparer.OrdinalIgnoreCase) != true && !_health.IsDown(h.Server.Key))
            .ToList();
    }

    /// <summary>Says whether a server sends this one's viewers less than the file needs to play.</summary>
    private static bool TooSlow(LinkStreamCheckResponse answer) => answer.Load is { StreamMbps: > 0 } load && answer.FileMbps > load.StreamMbps;

    /// <summary>Describes a server's answer as the engine reads it.</summary>
    private SourceOption OptionOf(SourceServer server, LinkStreamCheckResponse answer, bool own, long room)
        => new(server.PeerId, RatingOf(server), _configManager.Configuration.Servers.IndexOf(server), own, room, answer.Load?.Total ?? Math.Max(0, answer.StreamsInUse), SourceFile.Original, answer.Size, TooSlow(answer));

    /// <inheritdoc />
    public async Task<IReadOnlyList<LinkOffer>> CompareAsync(LinkEntry link, Guid userId, ConversionWish wish, ConversionSource? original, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(link);
        ArgumentNullException.ThrowIfNull(wish);
        var format = ConversionProfiles.FormatText(wish, false);
        var config = _configManager.Configuration;
        var tries = LinkFallback.Alternates(config, link).Select(a => (a.Server, Path: (string?)a.SourcePath)).ToList();
        if (ServerFor(link) is { } primary)
        {
            tries.Insert(0, (primary, null));
        }

        tries.RemoveAll(t => _health.IsDown(t.Server.Key) || (t.Server.LinkTakeMaxStreams > 0 && (Grants?.Streaming(t.Server.Key, link.LinkId, userId, link.IsSong) ?? 0) >= t.Server.LinkTakeMaxStreams));
        var answers = await Task.WhenAll(tries.Select(t => AskAsync(t.Server, t.Path is null ? link.LinkId : string.Empty, t.Path, userId, false, cancellationToken))).ConfigureAwait(false);
        var offers = new Dictionary<SourceOption, LinkOffer>(ReferenceEqualityComparer.Instance);

        // Every copy plays as long as its original, which says how many bits the original uses.
        var originalMisses = ConversionPlanner.Misses(original is null ? null : original with { RunTime = TimeSpan.FromTicks(answers.Max(a => a.Copy?.RunTimeTicks) ?? original.RunTime.Ticks) }, wish);
        for (var i = 0; i < tries.Count; i++)
        {
            var (server, path) = tries[i];
            var answer = answers[i];
            var room = answer.StreamLimit > 0 ? answer.StreamLimit - (long)Math.Max(0, answer.StreamsInUse) : long.MaxValue;
            if (answer.Allowed && (path is null || (link.Size > 0 && answer.Size == link.Size && !string.IsNullOrEmpty(answer.ItemId))))
            {
                // Converting makes the file fit the line, so only an original can be too slow. The source lets a viewer it already serves go on.
                var option = OptionOf(server, answer, path is null, Math.Max(1, room)) with { Misses = originalMisses };
                option = answer.ConvertsStreams ? option with { File = SourceFile.Convertible, TooSlow = false } : option;
                offers[option] = new LinkOffer(option, path is null ? LinkFallback.PrimaryOf(link) : new LinkRoute(server.Key, answer.ItemId!), null);
            }
            else if (answer.Copy is { Conversion: { IsValid: true } made, Size: > 0, RunTimeTicks: > 0 } copy && link.Size > 0 && made.OriginalSize == link.Size
                && Guid.TryParse(copy.ItemId, out _) && copy.Streams.Count is > 1 and <= LinkConversions.MaxTracks)
            {
                var option = OptionOf(server, answer, false, room) with
                {
                    File = string.Equals(made.Format, format, StringComparison.Ordinal) ? SourceFile.MatchingCopy : SourceFile.OtherCopy,
                    Size = copy.Size,
                    Misses = ConversionPlanner.Misses(new ConversionSource(Guid.Empty, "copy" + copy.Extension, false, copy.Streams, copy.Size, TimeSpan.FromTicks(copy.RunTimeTicks)), wish)
                };
                offers[option] = new LinkOffer(option, new LinkRoute(server.Key, copy.ItemId), copy);
            }
        }

        return SourceDecisionEngine.Order(offers.Keys, new SourceNeed(true, true, config.ConversionFallback)).Select(o => offers[o]).ToList();
    }

    /// <summary>How a server rated this one in its last answer, Medium until it answers.</summary>
    private ReaderRating RatingOf(SourceServer server) => _ratings.TryGetValue(server.Key, out var rating) ? rating : ReaderRating.Medium;

    /// <summary>
    /// Asks the link's own server and every other that holds the file at once, and picks among those that allow it with <see cref="SourceDecisionEngine"/>.
    /// A server that rates this one None is used only when nothing else allows the play.
    /// </summary>
    private async Task<LinkChoice> ChooseRatedAsync(LinkEntry link, SourceServer? primary, IReadOnlyList<PoolHolder> holders, Guid? userId, bool download, IReadOnlyCollection<string>? skip, CancellationToken cancellationToken)
    {
        var config = _configManager.Configuration;
        var tries = LinkFallback.Alternates(config, link).Select(a => (a.Server, Path: (string?)a.SourcePath)).ToList();
        if (primary is not null)
        {
            tries.Insert(0, (primary, null));
        }

        tries = tries.Where(t => skip?.Contains(t.Server.Key, StringComparer.OrdinalIgnoreCase) != true).ToList();
        // The link's own server is asked even when this server takes all it can from it, since its answer decides whether a holder may stand in.
        var holdersWait = holders.Count > 0 && primary is not null;
        var answers = await Task.WhenAll(tries.Select(t => Full(t.Server) && !(holdersWait && t.Path is null && ReferenceEquals(t.Server, primary))
            ? Task.FromResult(new LinkStreamCheckResponse { Reason = ReasonText.Of(TranslationKeys.LinkAtMostFrom, Taking(t.Server), t.Server.DisplayName) })
            : _health.IsDown(t.Server.Key)
                ? Task.FromResult(new LinkStreamCheckResponse { Reason = ReasonText.Of(TranslationKeys.LinkUnreachable, t.Server.DisplayName) })
                : t.Path is null
                    ? AskAsync(t.Server, link.LinkId, null, userId, download, cancellationToken)
                    : AskAlternateAsync(new LinkAlternate(t.Server, t.Path), link, userId, download, cancellationToken))).ConfigureAwait(false);

        var routes = new Dictionary<SourceOption, LinkRoute>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < tries.Count; i++)
        {
            var (server, path) = tries[i];
            if (!answers[i].Allowed || Full(server))
            {
                continue;
            }

            var candidate = OptionOf(server, answers[i], path is null, Room(server, answers[i]));
            routes[candidate] = path is null ? LinkFallback.PrimaryOf(link) : new LinkRoute(server.Key, answers[i].ItemId!);
        }

        // A holder stands in only for a play the link's own server allows, so every rule the source sets for this viewer holds.
        // It serves its pool file without being asked, within the streams this server takes from it.
        var sourceAllows = primary is not null && tries.Count > 0 && tries[0].Path is null && ReferenceEquals(tries[0].Server, primary) && answers[0].Allowed;
        foreach (var holder in holders.Where(h => sourceAllows && !Full(h.Server)))
        {
            var taking = Taking(holder.Server);
            var room = holder.Server.LinkTakeMaxStreams > 0 ? holder.Server.LinkTakeMaxStreams - (long)taking : long.MaxValue;
            routes[new SourceOption(holder.Server.PeerId, holder.Rating, config.Servers.IndexOf(holder.Server), false, room, taking)] = new HolderRoute(holder.Server.Key, link.LinkId, holder.FileId);
        }

        if (SourceDecisionEngine.Order(routes.Keys, new SourceNeed(!download)) is { Count: > 0 } order && order[0] is var best)
        {
            _logger.LogDebug("Playing the link {Path} from the server ranked best for it, rated {Rating}{Holder}", FormatUtilities.SanitizeForLog(link.LinkPath), best.Rating, routes[best] is HolderRoute ? ", from its pool cache" : string.Empty);
            return new LinkChoice(routes[best], null);
        }

        // Nobody else can play it, so the link's own server is asked after all.
        if (primary is not null && tries.Count > 0 && tries[0].Path is null && _health.IsDown(primary.Key) && !Full(primary))
        {
            var answer = await AskAsync(primary, link.LinkId, null, userId, download, cancellationToken).ConfigureAwait(false);
            if (answer.Allowed)
            {
                return new LinkChoice(LinkFallback.PrimaryOf(link), null);
            }

            answers[0] = answer;
        }

        var refusal = primary is null ? ReasonText.Of(TranslationKeys.LinkServerGone) : null;
        refusal ??= answers.Select(a => a.Reason).FirstOrDefault(r => !string.IsNullOrEmpty(r)) ?? ReasonText.Of(TranslationKeys.LinkServerFailed);
        var others = tries.Where(t => t.Path is not null).Select(t => t.Server.DisplayName).ToList();
        return new LinkChoice(null, others.Count == 0 ? refusal : ReasonText.Of(TranslationKeys.LinkAlsoTried, refusal, string.Join(", ", others)));

        int Taking(SourceServer server) => Grants?.Streaming(server.Key, link.LinkId, userId, link.IsSong) ?? 0;

        bool Full(SourceServer server) => server.LinkTakeMaxStreams > 0 && Taking(server) >= server.LinkTakeMaxStreams;

        // Returns the streams free between the two servers, with no limit as the most.
        long Room(SourceServer server, LinkStreamCheckResponse answer)
        {
            var theirs = (answer.StreamLimit > 0 ? answer.StreamLimit : int.MaxValue) - (long)Math.Max(0, answer.StreamsInUse);
            var mine = (server.LinkTakeMaxStreams > 0 ? server.LinkTakeMaxStreams : int.MaxValue) - (long)Taking(server);
            return Math.Min(theirs, mine);
        }
    }

    /// <summary>Asks another server, and refuses it unless it names the item and holds a file of the same size.</summary>
    private async Task<LinkStreamCheckResponse> AskAlternateAsync(LinkAlternate alternate, LinkEntry link, Guid? userId, bool download, CancellationToken cancellationToken)
    {
        var answer = await AskAsync(alternate.Server, string.Empty, alternate.SourcePath, userId, download, cancellationToken).ConfigureAwait(false);
        if (answer.Allowed && string.IsNullOrEmpty(answer.ItemId))
        {
            return new LinkStreamCheckResponse { Reason = ReasonText.Of(TranslationKeys.LinkNoItemNamed) };
        }

        if (answer.Allowed && link.Size > 0 && answer.Size != link.Size)
        {
            return new LinkStreamCheckResponse { Reason = answer.Size > 0 ? ReasonText.Of(TranslationKeys.LinkCopyOtherSize) : ReasonText.Of(TranslationKeys.LinkCopyNoSize) };
        }

        return answer;
    }

    /// <summary>Asks one server whether the play or download is allowed, and records whether it answered.</summary>
    private async Task<LinkStreamCheckResponse> AskAsync(SourceServer server, string itemId, string? path, Guid? userId, bool download, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(CheckTimeout);
        try
        {
            using var client = _clientFactory.Create(server);
            var answer = await client.CheckLinkStreamAsync(
                new LinkStreamCheckRequest
                {
                    ItemId = itemId,
                    Path = path,
                    Probe = userId is null,
                    ViewerId = LinkViewer.IdFor(server, userId),
                    Download = download
                },
                deadline.Token).ConfigureAwait(false);
            _health.Answered(server.Key);
            _ratings[server.Key] = answer.ReaderRating;

            // A source that did not check download permission cannot allow a download.
            if (download && answer.Allowed && !answer.DownloadAllowed)
            {
                return new LinkStreamCheckResponse { Reason = ReasonText.Of(TranslationKeys.LinkNeedsNewerForDownload, server.DisplayName) };
            }

            // Only an allowed answer carries the source's word on compatibility mode.
            if (answer.Allowed)
            {
                _compatible[server.Key] = answer.Compatibility;
            }
            else
            {
                answer.Reason = ReasonText.Clean(answer.Reason ?? ReasonText.Of(TranslationKeys.LinkSourceRefused), 300);
            }

            return answer;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _health.Failed(server.Key);
            _logger.LogWarning(ex, "Could not ask '{Server}' whether a link may play", server.DisplayName);
            return new LinkStreamCheckResponse { Reason = ReasonText.Of(TranslationKeys.LinkUnreachable, server.DisplayName) };
        }
    }
}
