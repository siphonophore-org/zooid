using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.Zooid.Models.ContentSync.Configuration;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using Siphonophore.Stolon;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Trickplay;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.MediaInfo;
using MediaBrowser.Model.Querying;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Jellyfin.Plugin.Zooid.Utilities;

namespace Jellyfin.Plugin.Zooid.Services.Links;

/// <summary>
/// A filter on Jellyfin's own routes, for this server's links only, that asks the source whether a user
/// may play a link, refuses at once when no server allows it, and records the user and server the link
/// route streams as. It also clears the link's loopback URL from every response so clients never see the
/// link's secret, gives each link's media source the size of its file, and answers a player's direct play or a
/// download by streaming from the source for that user.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class LinkPlaybackFilter : IAsyncActionFilter, IAsyncResultFilter
{
    private const string UserIdClaim = "Jellyfin-UserId";

    /// <summary>The controllers where a user asks to play, which ask the source before the link is probed.</summary>
    private static readonly string[] PlayControllers = { "MediaInfo", "UniversalAudio" };

    /// <summary>
    /// The controllers Jellyfin answers with no user, which players ask by address alone.
    /// A request with no user is let through on these while a viewer the source allowed is playing the link.
    /// </summary>
    private static readonly string[] SentWithoutAUser = { "Subtitle", "VideoAttachments" };

    /// <summary>The actions that hand out the item's file itself, which for a link is the .strm and its secret.</summary>
    private static readonly string[] FileActions = { "GetFile", "GetDownload" };

    /// <summary>The request item that keeps the versions the source refused, so the response leaves them out.</summary>
    private const string RefusedVersions = "Zooid.Link.RefusedVersions";

    /// <summary>The request item that keeps the links granted at a play, so the response ties its play session to them.</summary>
    private const string GrantedLinks = "Zooid.Link.Granted";

    private readonly ILibraryManager _libraryManager;
    private readonly ILinkRegistry _links;
    private readonly LinkGrants _grants;
    private readonly ILinkAccess _access;
    private readonly ILogger<LinkPlaybackFilter> _logger;
    private readonly LinkStreamer? _streamer;
    private readonly IServiceProvider? _services;
    private readonly LinkCache? _cache;
    private readonly LinkConversions? _conversions;
    private readonly IPluginConfigurationManager? _configManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="LinkPlaybackFilter"/> class.
    /// </summary>
    /// <param name="libraryManager">Finds the item and versions a request names.</param>
    /// <param name="links">Tells which paths are this server's links.</param>
    /// <param name="grants">Records the users the source allowed to play a link.</param>
    /// <param name="access">Picks the server a link streams from.</param>
    /// <param name="logger">Writes log entries.</param>
    /// <param name="streamer">Streams a direct play for its user, or null to leave it to Jellyfin.</param>
    /// <param name="configManager">Reads whether links stream directly, or null to stream them directly.</param>
    /// <param name="services">Resolves the user and trickplay managers on demand, or null.</param>
    /// <param name="cache">The link cache a held file plays from, or null.</param>
    /// <param name="conversions">Opens converted streams, or null to play originals only.</param>
    public LinkPlaybackFilter(ILibraryManager libraryManager, ILinkRegistry links, LinkGrants grants, ILinkAccess access, ILogger<LinkPlaybackFilter> logger, LinkStreamer? streamer = null, IPluginConfigurationManager? configManager = null, IServiceProvider? services = null, LinkCache? cache = null, LinkConversions? conversions = null)
    {
        ArgumentNullException.ThrowIfNull(libraryManager);
        ArgumentNullException.ThrowIfNull(links);
        ArgumentNullException.ThrowIfNull(grants);
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(logger);
        _cache = cache;
        _conversions = conversions;
        _services = services;
        _streamer = streamer;
        _configManager = configManager;
        _libraryManager = libraryManager;
        _links = links;
        _grants = grants;
        _access = access;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        if (await DownloadLinkAsync(context).ConfigureAwait(false) is { } download)
        {
            context.Result = download;
            return;
        }

        if (await PlaySongFileAsync(context).ConfigureAwait(false) is { } song)
        {
            context.Result = song;
            return;
        }

        // Any other read of a link's own file hands out its .strm, and so its secret.
        if (DownloadsALink(context))
        {
            context.Result = new ObjectResult(ServerWording.Get(TranslationKeys.LinkNoDownloadHere)) { StatusCode = StatusCodes.Status403Forbidden };
            return;
        }

        ReadSubtitlesFromOriginal(context);
        var links = FindLinks(context, out var controller, out var versions);
        if (links.Count == 0 && StreamsAnUnknownLink(context))
        {
            context.Result = Refused(ReasonText.Of(TranslationKeys.LinkPressPlayAgain));
            return;
        }

        if (links.Count > 0)
        {
            // Jellyfin would read the .strm itself for a song, so each request names the source that holds its address.
            if (links[0].Link.IsSong)
            {
                context.ActionArguments["mediaSourceId"] = LinkSongSource.IdFor(links[0].VersionId);
            }

            var userId = Guid.TryParse(context.HttpContext.User.FindFirst(UserIdClaim)?.Value, out var id) && id != Guid.Empty ? id : (Guid?)null;

            // Jellyfin serves the .strm of anything but a video as a plain file, secret included, and only a song has a source of its own.
            if (string.Equals(controller, "Library", StringComparison.Ordinal) || !Streams(_libraryManager.GetItemById(LinkItemId(context)), links[0].Link))
            {
                context.Result = new ObjectResult(ServerWording.Get(TranslationKeys.LinkNoDownloadHere)) { StatusCode = StatusCodes.Status403Forbidden };
                return;
            }

            // Music players stream a song without asking for playback first, so that request asks the source itself.
            var unasked = string.Equals(controller, "Audio", StringComparison.Ordinal) && links[0].Link.IsSong
                && userId is { } listener && !_grants.Refresh(links[0].Link.LinkId, listener);

            if (unasked || PlayControllers.Contains(controller, StringComparer.Ordinal))
            {
                if (userId is null)
                {
                    context.Result = Refused(ReasonText.Of(TranslationKeys.LinkWhoIsPlaying));
                    return;
                }

                // Each version is checked here first, since Jellyfin has not yet checked the user.
                var choices = await Task.WhenAll(links.Select(l => ChooseAsync(l.VersionId, l.Link, userId.Value, context.HttpContext.RequestAborted))).ConfigureAwait(false);
                var refused = new HashSet<Guid>();
                var granted = new List<string>();
                for (var i = 0; i < links.Count; i++)
                {
                    if (choices[i].Route is { } route)
                    {
                        _grants.Grant(links[i].Link.LinkId, userId.Value, route, links[i].Link.IsSong);
                        granted.Add(links[i].Link.LinkId);
                    }
                    else
                    {
                        _logger.LogDebug("Refused to play the link {Path}: {Reason}", FormatUtilities.SanitizeForLog(links[i].Link.LinkPath), FormatUtilities.SanitizeForLog(ReasonText.English(choices[i].Refusal), 300));
                        refused.Add(links[i].VersionId);
                    }
                }

                // Nothing is left to play when every version is a refused link.
                if (refused.Count == versions)
                {
                    context.Result = Refused(choices[0].Refusal ?? ReasonText.Of(TranslationKeys.LinkNoneAllowed));
                    return;
                }

                if (refused.Count > 0)
                {
                    context.HttpContext.Items[RefusedVersions] = refused;
                }

                if (Compatibility != LinkCompatibilityMode.Disabled)
                {
                    context.HttpContext.Items[GrantedLinks] = (userId.Value, granted);
                }

                // An argument left at its default would redirect the client to the link's URL.
                if (string.Equals(controller, "UniversalAudio", StringComparison.Ordinal))
                {
                    context.ActionArguments["enableRedirection"] = false;
                }

                if (string.Equals(controller, "MediaInfo", StringComparison.Ordinal))
                {
                    await OpenConversionsAsync(context, links, choices, userId.Value, named: versions == 1).ConfigureAwait(false);
                }

                if (unasked && StreamsHere(context, controller))
                {
                    context.Result = new LinkStreamResult(_streamer!, links[0].Link, new LinkGrant(userId.Value, false, choices[0].Route));
                    return;
                }
            }
            else if (userId is null && SessionUser(context, links[0].Link) is { } sessionUser)
            {
                // A player that sends no token is read as the user whose play opened its play session.
                if (!PlaysWithoutToken(links[0].Link, sessionUser))
                {
                    _logger.LogDebug("Refused a {Controller} request with no token for the link {Path}, since it is not cached here", controller, FormatUtilities.SanitizeForLog(links[0].Link.LinkPath));
                    context.Result = new ObjectResult(ServerWording.Get(TranslationKeys.LinkCompatibilityNotCached)) { StatusCode = StatusCodes.Status403Forbidden };
                    return;
                }

                _grants.Refresh(links[0].Link.LinkId, sessionUser);
                ReadConverted(context, controller, links[0].VersionId, sessionUser);
                if (StreamsHere(context, controller))
                {
                    context.Result = new LinkStreamResult(_streamer!, links[0].Link, new LinkGrant(sessionUser, false, _grants.RouteFor(links[0].Link.LinkId, sessionUser)));
                    return;
                }
            }
            else if (userId is null && SentWithoutAUser.Contains(controller, StringComparer.Ordinal) && _grants.HasViewer(links[0].Link.LinkId))
            {
                // Players such as webOS ask for these with no token, as Jellyfin allows for any item. They are read as the viewer playing the link now.
            }
            else if (userId is not { } streaming || !_grants.Refresh(links[0].Link.LinkId, streaming))
            {
                // A stream nobody asked to play would read the link as whoever last did.
                _logger.LogDebug(
                    "Refused a {Controller} request for the link {Path}, since {Who} holds no permission to play it",
                    controller,
                    FormatUtilities.SanitizeForLog(links[0].Link.LinkPath),
                    userId is null ? "a request with no user" : "its user");
                context.Result = Refused(ReasonText.Of(TranslationKeys.LinkPressPlayAgain));
                return;
            }
            else if (!StreamsHere(context, controller))
            {
                ReadConverted(context, controller, links[0].VersionId, streaming);
            }
            else
            {
                // Streaming here names the user, which the link's own address cannot.
                context.Result = new LinkStreamResult(_streamer!, links[0].Link, new LinkGrant(streaming, false, _grants.RouteFor(links[0].Link.LinkId, streaming)));
                return;
            }
        }

        await next().ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task OnResultExecutionAsync(ResultExecutingContext context, ResultExecutionDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        // A failure here must never break one of Jellyfin's own responses.
        try
        {
            if (context.Result is ObjectResult { Value: { } value } result)
            {
                // A lazy list would be rebuilt when written, losing the changes made here.
                if (value is IEnumerable<BaseItemDto> lazyItems and not ICollection<BaseItemDto>)
                {
                    value = lazyItems.ToList();
                    result.Value = value;
                }
                else if (value is IEnumerable<RecommendationDto> lazyGroups and not ICollection<RecommendationDto>)
                {
                    value = lazyGroups.ToList();
                    result.Value = value;
                }

                // A player that streams with no token names only this play session.
                if (value is PlaybackInfoResponse { PlaySessionId: { } playSession }
                    && context.HttpContext.Items.TryGetValue(GrantedLinks, out var tied)
                    && tied is (Guid player, List<string> grantedLinks))
                {
                    foreach (var linkId in grantedLinks)
                    {
                        _grants.BindSession(playSession, linkId, player);
                    }
                }

                // The versions the source refused this user are not offered to their player.
                if (value is PlaybackInfoResponse playback
                    && playback.MediaSources is not null
                    && context.HttpContext.Items.TryGetValue(RefusedVersions, out var held)
                    && held is HashSet<Guid> refused)
                {
                    playback.MediaSources = playback.MediaSources.Where(s => !Guid.TryParse(s?.Id, out var version) || !refused.Contains(version)).ToArray();
                }

                // A song plays only from the source that holds its address, which the player knows by the item's own ID.
                if (value is PlaybackInfoResponse { MediaSources: { } offered } heard && RouteItemId(context) is { } heardId
                    && offered.FirstOrDefault(s => string.Equals(s?.Id, LinkSongSource.IdFor(heardId), StringComparison.Ordinal)) is { } songSource)
                {
                    songSource.Id = heardId.ToString("N", System.Globalization.CultureInfo.InvariantCulture);
                    heard.MediaSources = new[] { songSource };
                }

                // A song's own source is its .strm, whose size says nothing about the song.
                foreach (var source in Items(value).SelectMany(i => i?.MediaSources ?? Array.Empty<MediaSourceInfo>())
                    .Where(s => s?.Path?.EndsWith(LinkPaths.Extension, StringComparison.OrdinalIgnoreCase) == true))
                {
                    source.Size = LinkedSize(source) ?? source.Size;
                }

                var linked = Items(value).Where(i => i?.MediaSources?.Any(s => LinkFiles.PointsAtLinkRoute(s?.Path)) == true).ToList();
                foreach (var source in LinkSources(value))
                {
                    // Jellyfin reads the size of the .strm, so the file's own size is put back.
                    if (LinkedSize(source) is { } size)
                    {
                        source.Size = size;
                    }

                    source.IsRemote = false;
                    source.Protocol = MediaProtocol.File;
                    source.Path = null;
                }

                if (value is PlaybackInfoResponse { MediaSources: not null } played)
                {
                    OfferConverted(played, Guid.TryParse(context.HttpContext.User.FindFirst(UserIdClaim)?.Value, out var viewer) ? viewer : Guid.Empty);
                }

                foreach (var item in linked)
                {
                    await ListTrickplayAsync(item).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not clear link addresses from a response, so it goes out unchanged");
        }

        await next().ConfigureAwait(false);
    }

    /// <summary>
    /// Opens a converted stream for each link a user is about to play, and has Jellyfin answer with it. A link that is cached
    /// here, a player that takes files only as they are, a user who may not have videos repackaged, and a play with an image
    /// subtitle get the original.
    /// </summary>
    private async Task OpenConversionsAsync(ActionExecutingContext context, List<(Guid VersionId, LinkEntry Link)> links, LinkChoice[] choices, Guid userId, bool named)
    {
        // A request with no device profile only reads about the file, and must not end what is playing.
        if (_conversions is null || RouteItemId(context) is not { } itemId || Posted(context, "DeviceProfile") is null)
        {
            return;
        }

        var allowed = _conversions.Wanted && Posted(context, "EnableTranscoding") is not false
            && !(context.ActionArguments.TryGetValue("enableTranscoding", out var transcodes) && transcodes is false)
            && _services?.GetService<IUserManager>()?.GetUserById(userId)?.HasPermission(PermissionKind.EnablePlaybackRemuxing) != false;

        for (var i = 0; i < links.Count; i++)
        {
            if (!allowed || choices[i].Route is null || _cache?.Holds(links[i].Link.LinkId) == true || PicksImageSubtitle(context, links[i].VersionId))
            {
                _conversions.Close(links[i].VersionId, userId);
                continue;
            }

            var opened = await _conversions.OpenAsync(links[i].Link, itemId, links[i].VersionId, userId, context.HttpContext.RequestAborted).ConfigureAwait(false);
            if (opened is null)
            {
                continue;
            }

            // The copy is read as a stream of its own. The link's own stays open beside it, for its subtitles and the checks of each read.
            _grants.Grant(links[i].Link.LinkId, userId, opened.Copy is null ? opened.Route : choices[i].Route);
            if (opened.Copy is { } copy)
            {
                _grants.Grant(copy.LinkId, userId, opened.Route);
            }

            // The only version asked about is answered with the converted stream alone.
            if (named)
            {
                context.ActionArguments["mediaSourceId"] = opened.Id;
            }
        }
    }

    /// <summary>Lists a version's image subtitles, which are inside the original only and cannot be read apart from its picture.</summary>
    private IEnumerable<MediaBrowser.Model.Entities.MediaStream> ImageSubtitles(Guid versionId)
        => _services?.GetService<IMediaSourceManager>()?.GetMediaStreams(versionId)
            .Where(s => s.Type == MediaBrowser.Model.Entities.MediaStreamType.Subtitle && !s.IsExternal && !s.IsTextSubtitleStream) ?? [];

    private bool PicksImageSubtitle(ActionExecutingContext context, Guid versionId)
        => (Posted(context, "SubtitleStreamIndex") ?? (context.ActionArguments.TryGetValue("subtitleStreamIndex", out var named) ? named : null)) is int picked
            && ImageSubtitles(versionId).Any(s => s.Index == picked);

    /// <summary>Reads one value of the playback request a player posted, whose type belongs to Jellyfin's own API.</summary>
    private static object? Posted(ActionExecutingContext context, string name)
        => context.ActionArguments.Values.Where(a => a is not null and not string).Select(a => a!.GetType().GetProperty(name)?.GetValue(a)).FirstOrDefault(v => v is not null);

    /// <summary>Has a request for a link's stream read the converted stream its user has open.</summary>
    private void ReadConverted(ActionExecutingContext context, string? controller, Guid versionId, Guid userId)
    {
        if (controller is "DynamicHls" or "Videos" && !IsDirectPlay(context, controller)
            && _conversions?.Find(LinkConversions.IdFor(versionId, userId)) is { } open)
        {
            context.ActionArguments["mediaSourceId"] = open.Id;
        }
    }

    /// <summary>
    /// Has a subtitle request that names a converted stream read the original, since a converted stream holds no subtitles.
    /// Jellyfin names it in the subtitle lists it writes beside a stream.
    /// </summary>
    private void ReadSubtitlesFromOriginal(ActionExecutingContext context)
    {
        if (context.ActionDescriptor is ControllerActionDescriptor { ControllerName: "Subtitle" or "VideoAttachments" })
        {
            foreach (var (name, value) in context.ActionArguments.ToList())
            {
                if (value is string id && _conversions?.Find(id) is { } open)
                {
                    context.ActionArguments[name] = open.VersionId.ToString("N", System.Globalization.CultureInfo.InvariantCulture);
                }
            }
        }
    }

    /// <summary>
    /// Puts each converted stream of a playback answer in the place and under the ID of the version it stands in for.
    /// Jellyfin lists the streams of every user who plays the item, so those of anyone else are left out first.
    /// The original's image subtitles are listed as ones that need a new stream, so a player asks again when one is picked.
    /// </summary>
    private void OfferConverted(PlaybackInfoResponse played, Guid userId)
    {
        played.MediaSources = played.MediaSources.Where(s => _conversions?.Find(s?.Id) is not { } open || open.UserId == userId).ToArray();
        foreach (var source in played.MediaSources.Where(s => _conversions?.Find(s?.Id) is not null).ToList())
        {
            var version = _conversions!.Find(source.Id)!.VersionId;
            var (from, to) = (source.Id, version.ToString("N", System.Globalization.CultureInfo.InvariantCulture));
            played.MediaSources = played.MediaSources.Where(s => !string.Equals(s?.Id, to, StringComparison.OrdinalIgnoreCase)).ToArray();
            source.Id = to;
            source.Size = null;
            source.TranscodingUrl = source.TranscodingUrl?.Replace(from, to, StringComparison.OrdinalIgnoreCase);
            foreach (var stream in source.MediaStreams ?? new List<MediaBrowser.Model.Entities.MediaStream>())
            {
                stream.DeliveryUrl = stream.DeliveryUrl?.Replace(from, to, StringComparison.OrdinalIgnoreCase);
            }

            var images = ImageSubtitles(version).ToList();
            images.ForEach(s => s.DeliveryMethod = MediaBrowser.Model.Dlna.SubtitleDeliveryMethod.Encode);
            source.MediaStreams = (source.MediaStreams ?? []).Concat(images).ToList();

            foreach (var attachment in source.MediaAttachments ?? new List<MediaBrowser.Model.Entities.MediaAttachment>())
            {
                attachment.DeliveryUrl = attachment.DeliveryUrl?.Replace(from, to, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    /// <summary>The items a response carries.</summary>
    private static IEnumerable<BaseItemDto> Items(object value)
        => value switch
        {
            BaseItemDto item => new[] { item },
            QueryResult<BaseItemDto> page => page.Items ?? Enumerable.Empty<BaseItemDto>(),
            IEnumerable<BaseItemDto> items => items,
            IEnumerable<RecommendationDto> groups => groups.Where(g => g?.Items is not null).SelectMany(g => g.Items),
            AllThemeMediaResult themes => new[] { themes.ThemeVideosResult, themes.ThemeSongsResult, themes.SoundtrackSongsResult }
                .Where(t => t?.Items is not null).SelectMany(t => t.Items),
            _ => Enumerable.Empty<BaseItemDto>()
        };

    /// <summary>The media sources in a response whose path is a link's URL, the only ones ever changed.</summary>
    private static IEnumerable<MediaSourceInfo> LinkSources(object value)
    {
        var sources = value is PlaybackInfoResponse playback
            ? playback.MediaSources
            : Items(value).Where(i => i?.MediaSources is not null).SelectMany(i => i.MediaSources);

        return sources?.Where(s => LinkFiles.PointsAtLinkRoute(s?.Path)).ToList() ?? Enumerable.Empty<MediaSourceInfo>();
    }

    /// <summary>The size of the file a link's media source stands in for, or null when this server has not recorded it.</summary>
    private long? LinkedSize(MediaSourceInfo source)
        => Guid.TryParse(source.Id, out var id)
            && _libraryManager.GetItemById(id)?.Path is { } path
            && _links.Find(path) is { Size: > 0 } link
                ? link.Size
                : null;

    /// <summary>
    /// Lists the trickplay images a link took from its source, since Jellyfin leaves trickplay out of an
    /// item whose file is remote, which a .strm is.
    /// </summary>
    private async Task ListTrickplayAsync(BaseItemDto item)
    {
        if (_services?.GetService<ITrickplayManager>() is not { } trickplay)
        {
            return;
        }

        foreach (var source in item.MediaSources)
        {
            if (source?.Id is null || !Guid.TryParse(source.Id, out var version) || item.Trickplay?.ContainsKey(source.Id) == true)
            {
                continue;
            }

            var sets = await trickplay.GetTrickplayResolutions(version).ConfigureAwait(false);
            if (sets is { Count: > 0 })
            {
                item.Trickplay ??= new Dictionary<string, Dictionary<int, TrickplayInfoDto>>();
                item.Trickplay[source.Id] = sets.ToDictionary(set => set.Key, set => new TrickplayInfoDto(set.Value));
            }
        }
    }

    /// <summary>
    /// Whether an action plays, streams, or hands out a link. Everything else on these controllers, such
    /// as merging versions, passes through.
    /// </summary>
    private static bool Watched(ControllerActionDescriptor descriptor)
        => descriptor.ControllerName switch
        {
            "MediaInfo" => descriptor.ActionName.Contains("PlaybackInfo", StringComparison.Ordinal),
            "UniversalAudio" or "DynamicHls" => true,

            // Only a user the source already allowed may read the stream.
            "Videos" or "Audio" => descriptor.ActionName.Contains("Stream", StringComparison.Ordinal),

            // Subtitles and fonts inside the file are read through the link.
            "Subtitle" => descriptor.ActionName is "GetSubtitle" or "GetSubtitleWithTicks" or "GetSubtitlePlaylist",
            "VideoAttachments" => true,
            "Library" => FileActions.Contains(descriptor.ActionName, StringComparer.Ordinal),
            _ => false
        };

    /// <summary>
    /// Whether a user may play a cached link under this server's own rules, which Jellyfin has not yet
    /// applied when this filter runs. Anyone else is asked about at the source.
    /// </summary>
    private bool MayPlayFromCache(Guid versionId, Guid userId, LinkEntry link)
    {
        if (_cache?.Holds(link.LinkId) != true)
        {
            return false;
        }

        var user = _services?.GetService<IUserManager>()?.GetUserById(userId);
        return user is not null
            && !user.HasPermission(PermissionKind.IsDisabled)
            && user.HasPermission(PermissionKind.EnableMediaPlayback)
            && _libraryManager.GetItemById(versionId)?.IsVisible(user) == true;
    }

    /// <summary>
    /// Whether this server's own rules let a user play an item, being enabled, allowed to play media, and able
    /// to see it. With no user manager to ask, which is only so outside a running server, nothing is refused.
    /// </summary>
    private bool MaySeeHere(Guid versionId, Guid userId)
    {
        if (_services?.GetService<IUserManager>() is not { } users)
        {
            return true;
        }

        var user = users.GetUserById(userId);
        return user is not null
            && !user.HasPermission(PermissionKind.IsDisabled)
            && user.HasPermission(PermissionKind.EnableMediaPlayback)
            && _libraryManager.GetItemById(versionId)?.IsVisible(user) == true;
    }

    /// <summary>How this server plays links for clients that send no token.</summary>
    private LinkCompatibilityMode Compatibility => _configManager?.Configuration.LinkCompatibility ?? LinkCompatibilityMode.Disabled;

    /// <summary>
    /// The user whose play opened the play session a request with no token names, while compatibility mode is on
    /// and their grant on the link is live, or null.
    /// </summary>
    private Guid? SessionUser(FilterContext context, LinkEntry link)
        => Compatibility == LinkCompatibilityMode.Disabled
            ? null
            : _grants.SessionUser(context.HttpContext.Request.Query["PlaySessionId"].ToString(), link.LinkId);

    /// <summary>
    /// Whether a link may play for a client that sends no token: from the link cache always, and from its source
    /// only with compatibility mode enabled here and allowed by that source. A file not yet cached is queued.
    /// </summary>
    private bool PlaysWithoutToken(LinkEntry link, Guid userId)
    {
        if (_cache?.Holds(link.LinkId) == true)
        {
            return true;
        }

        // A holder serves under the word of the link's own server, which is asked in its place.
        var route = _grants.RouteFor(link.LinkId, userId) ?? LinkFallback.PrimaryOf(link);
        var server = route is HolderRoute ? link.ServerKey ?? string.Empty : route.ServerKey;
        if (Compatibility == LinkCompatibilityMode.Enabled && _access.AllowsCompatibility(server))
        {
            return true;
        }

        _services?.GetService<LinkCacheFiller>()?.Enqueue(link.LinkId, CacheReason.Played, userId);
        return false;
    }

    /// <summary>Whether a link's item can be streamed, which a video and a song can. The .strm of any other audio is never followed.</summary>
    private static bool Streams(BaseItem? item, LinkEntry link)
        => item is Video || (link.IsSong && item is Audio and not AudioBook);

    /// <summary>
    /// Whether a request streams an audio item whose .strm holds a link's address but has no row, as when its row was
    /// removed or could not be read. Jellyfin would send that .strm as it is.
    /// </summary>
    private bool StreamsAnUnknownLink(ActionExecutingContext context)
        => context.ActionDescriptor is ControllerActionDescriptor { ControllerName: "Audio" or "UniversalAudio" or "Videos" or "DynamicHls" } descriptor
            && Watched(descriptor)
            && new[] { RouteItemId(context), NamedVersion(context) }
                .Any(id => id is { } itemId && _libraryManager.GetItemById(itemId) is Audio { Path: { } path } && HoldsALink(path));

    /// <summary>
    /// Picks where a user's play of one version streams from. This server's own rules come first, then the link cache, then the source.
    /// </summary>
    private Task<LinkChoice> ChooseAsync(Guid versionId, LinkEntry link, Guid userId, CancellationToken cancellationToken)
        => !MaySeeHere(versionId, userId)
            ? Task.FromResult(new LinkChoice(null, ReasonText.Of(TranslationKeys.LinkMayNotPlay)))
            : MayPlayFromCache(versionId, userId, link)
                ? Task.FromResult(new LinkChoice(LinkFallback.PrimaryOf(link), null))
                : _access.ChooseAsync(link, userId, null, cancellationToken);

    /// <summary>
    /// Answers Jellyfin's file route for a linked song with the song itself, since music players play from that route.
    /// Null when the request is for anything else, or names no user.
    /// </summary>
    private async Task<IActionResult?> PlaySongFileAsync(ActionExecutingContext context)
    {
        if (_streamer is null
            || context.ActionDescriptor is not ControllerActionDescriptor { ControllerName: "Library", ActionName: "GetFile" }
            || RouteItemId(context) is not { } itemId
            || !Guid.TryParse(context.HttpContext.User.FindFirst(UserIdClaim)?.Value, out var userId) || userId == Guid.Empty)
        {
            return null;
        }

        var links = FindLinks(context, out _, out _);
        if (links.FirstOrDefault(l => l.VersionId == itemId) is not { Link: { IsSong: true } link } || !Streams(_libraryManager.GetItemById(itemId), link))
        {
            return null;
        }

        if (!_grants.Refresh(link.LinkId, userId))
        {
            var choice = await ChooseAsync(itemId, link, userId, context.HttpContext.RequestAborted).ConfigureAwait(false);
            if (choice.Route is not { } route)
            {
                _logger.LogDebug("Refused to play the link {Path}: {Reason}", FormatUtilities.SanitizeForLog(link.LinkPath), FormatUtilities.SanitizeForLog(ReasonText.English(choice.Refusal), 300));
                return Refused(choice.Refusal ?? ReasonText.Of(TranslationKeys.LinkNoneAllowed));
            }

            _grants.Grant(link.LinkId, userId, route, song: true);
        }

        return new LinkStreamResult(_streamer, link, new LinkGrant(userId, false, _grants.RouteFor(link.LinkId, userId)));
    }

    /// <summary>Whether this server streams a request itself, being a direct play while <c>StreamLinksDirectly</c> is on.</summary>
    private bool StreamsHere(FilterContext context, string? controller)
        => _streamer is not null && _configManager?.Configuration.StreamLinksDirectly != false && IsDirectPlay(context, controller);

    /// <summary>Whether a request is a player's direct play, a stream route asked for the file as it is.</summary>
    private static bool IsDirectPlay(FilterContext context, string? controller)
        => controller is "Videos" or "Audio"
            && bool.TryParse(context.HttpContext.Request.Query["static"].ToString(), out var asIs)
            && asIs;

    /// <summary>The item a route names, or the empty id when it names none.</summary>
    private static Guid LinkItemId(FilterContext context) => RouteItemId(context) ?? Guid.Empty;

    /// <summary>
    /// Whether Jellyfin's download or file route reaches a .strm that points at the link route, judged from the
    /// file itself so it holds while the link table cannot be read. A file that cannot be read is refused,
    /// since it cannot be shown not to be a link.
    /// </summary>
    private bool DownloadsALink(ActionExecutingContext context)
    {
        if (context.ActionDescriptor is not ControllerActionDescriptor { ControllerName: "Library" } descriptor
            || !FileActions.Contains(descriptor.ActionName, StringComparer.Ordinal))
        {
            return false;
        }

        foreach (var id in new[] { RouteItemId(context), NamedVersion(context) })
        {
            if (id is { } itemId && _libraryManager.GetItemById(itemId)?.Path is { } path && HoldsALink(path))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether a path is a .strm that holds a link's address, or one that cannot be read to tell.</summary>
    private bool HoldsALink(string path)
    {
        if (!path.EndsWith(LinkPaths.Extension, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        try
        {
            return _links.Find(path) is not null || LinkFiles.PointsAtLinkRoute(LinkFiles.ReadUrl(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Could not read {Path} to tell whether it is a link, so it is refused", FormatUtilities.SanitizeForLog(path));
            return true;
        }
    }

    /// <summary>
    /// Answers Jellyfin's download route for a link with the file itself, or null when the request is not a
    /// download of a known link. A cached file follows this server's rules only, and any other asks a server that holds it.
    /// </summary>
    private async Task<IActionResult?> DownloadLinkAsync(ActionExecutingContext context)
    {
        if (_streamer is null
            || context.ActionDescriptor is not ControllerActionDescriptor { ControllerName: "Library", ActionName: "GetDownload" }
            || RouteItemId(context) is not { } itemId)
        {
            return null;
        }

        // Jellyfin downloads the item the route names, whatever version a query names.
        var links = FindLinks(context, out _, out _);
        if (links.FirstOrDefault(l => l.VersionId == itemId) is not { Link: { } link })
        {
            return null;
        }

        if (!Guid.TryParse(context.HttpContext.User.FindFirst(UserIdClaim)?.Value, out var userId) || userId == Guid.Empty)
        {
            return Refused(ReasonText.Of(TranslationKeys.LinkWhoIsDownloading));
        }

        if (!MayDownloadHere(itemId, userId))
        {
            return new ObjectResult(ServerWording.Get(TranslationKeys.LinkMayNotDownload)) { StatusCode = StatusCodes.Status403Forbidden };
        }

        // A cached file is this server's own, so the source is not asked, as for a play.
        if (_cache?.Holds(link.LinkId) == true)
        {
            var own = LinkFallback.PrimaryOf(link);
            _grants.Grant(link.LinkId, userId, own, link.IsSong);
            return new LinkStreamResult(_streamer, link, new LinkGrant(userId, false, own, Download: true), Path.GetFileName(link.CopiedPath));
        }

        var choice = await _access.ChooseForDownloadAsync(link, userId, null, context.HttpContext.RequestAborted).ConfigureAwait(false);
        if (choice.Route is not { } route)
        {
            _logger.LogDebug("Refused to download the link {Path}: {Reason}", FormatUtilities.SanitizeForLog(link.LinkPath), FormatUtilities.SanitizeForLog(ReasonText.English(choice.Refusal), 300));
            return Refused(choice.Refusal ?? ReasonText.Of(TranslationKeys.LinkNoneAllowed));
        }

        // The grant counts the download against this server's own stream limits, as a play is.
        _grants.Grant(link.LinkId, userId, route, link.IsSong);
        return new LinkStreamResult(_streamer, link, new LinkGrant(userId, false, route, Download: true), Path.GetFileName(link.CopiedPath));
    }

    /// <summary>Whether this server's own rules let a user download an item, which also needs download permission.</summary>
    private bool MayDownloadHere(Guid itemId, Guid userId)
        => MaySeeHere(itemId, userId)
            && (_services?.GetService<IUserManager>() is not { } users
                || users.GetUserById(userId)?.HasPermission(PermissionKind.EnableContentDownloading) == true);

    /// <summary>The item a route names, which Jellyfin calls routeItemId for subtitles and videoId for attachments.</summary>
    private static Guid? RouteItemId(FilterContext context)
    {
        // The subtitle route names its item routeItemId and lets a query itemId replace it.
        if (context.RouteData.Values.ContainsKey("routeItemId")
            && Guid.TryParse(context.HttpContext.Request.Query["itemId"].ToString(), out var queried))
        {
            return queried;
        }

        foreach (var name in new[] { "itemId", "routeItemId", "videoId" })
        {
            if (Guid.TryParse(context.RouteData.Values[name]?.ToString(), out var id))
            {
                return id;
            }
        }

        return null;
    }

    /// <summary>Builds the 403 answer that tells the player why the source refused.</summary>
    private static ObjectResult Refused(string reason)
        => new(ServerWording.Format(TranslationKeys.LinkRefusedBySource, ReasonText.Read(reason, ServerWording.Language))) { StatusCode = StatusCodes.Status403Forbidden };

    /// <summary>
    /// The version of the item a request names in a query value, a route value, or the posted playback request,
    /// read in the order Jellyfin reads them so the version checked is the version Jellyfin goes on to read.
    /// </summary>
    private static Guid? NamedVersion(FilterContext context)
    {
        var routeOnly = string.Equals(context.RouteData.Values["controller"]?.ToString(), "VideoAttachments", StringComparison.OrdinalIgnoreCase);

        // Jellyfin's attachment route reads only the route value, so a query value is ignored.
        if (!routeOnly && Guid.TryParse(context.HttpContext.Request.Query["mediaSourceId"].ToString(), out var queried))
        {
            return queried;
        }

        foreach (var name in new[] { "mediaSourceId", "routeMediaSourceId" })
        {
            if (Guid.TryParse(context.RouteData.Values[name]?.ToString(), out var routed))
            {
                return routed;
            }
        }

        if (context is ActionExecutingContext executing)
        {
            foreach (var argument in executing.ActionArguments.Values)
            {
                if (argument is not null and not string
                    && argument.GetType().GetProperty("MediaSourceId")?.GetValue(argument) is string posted
                    && Guid.TryParse(posted, out var named))
                {
                    return named;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Finds the links a request touches, each with the version of the item it is, and counts the versions
    /// looked at. A request to play touches every version's link unless it names one, and a stream reads
    /// the version it names or the item's own.
    /// </summary>
    private List<(Guid VersionId, LinkEntry Link)> FindLinks(FilterContext context, out string? controller, out int versions)
    {
        controller = null;
        versions = 0;
        var found = new List<(Guid, LinkEntry)>();

        // A failed lookup must never break playback of anything else.
        try
        {
            if (context.ActionDescriptor is not ControllerActionDescriptor descriptor
                || !Watched(descriptor)
                || RouteItemId(context) is not { } itemId
                || _libraryManager.GetItemById(itemId) is not { } item)
            {
                return found;
            }

            controller = descriptor.ControllerName;
            var named = NamedVersion(context) is { } asked ? _conversions?.Find(asked.ToString("N", System.Globalization.CultureInfo.InvariantCulture))?.VersionId ?? asked : (Guid?)null;
            var all = new List<BaseItem> { item };

            // A stream reads one version, so only a play request looks them all up.
            if (!PlayControllers.Contains(controller, StringComparer.Ordinal))
            {
                if (named is { } one && one != item.Id && _libraryManager.GetItemById(one) is { } version)
                {
                    all.Add(version);
                }
            }
            else if (item is Video video)
            {
                all.AddRange((_libraryManager.GetLocalAlternateVersionIds(video) ?? Enumerable.Empty<Guid>())
                    .Select(id => _libraryManager.GetItemById(id))
                    .Where(version => version is not null)!);
                all.AddRange(_libraryManager.GetLinkedAlternateVersions(video) ?? Enumerable.Empty<Video>());
            }

            var touched = named is { } wanted && all.Any(v => v.Id == wanted)
                ? all.Where(v => v.Id == wanted).Take(1).ToList()
                : PlayControllers.Contains(controller, StringComparer.Ordinal) ? all.DistinctBy(v => v.Id).ToList() : all.Take(1).ToList();
            versions = touched.Count;
            foreach (var version in touched)
            {
                if (version.Path is { } path && path.EndsWith(LinkPaths.Extension, StringComparison.OrdinalIgnoreCase) && _links.Find(path) is { } link)
                {
                    found.Add((version.Id, link));
                }
            }

            return found;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not tell whether a playback request is for a link, so it goes through unchanged");
            found.Clear();
            return found;
        }
    }
}
