using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Services.Clients;
using Jellyfin.Plugin.Zooid.Configuration;
using Jellyfin.Plugin.Zooid.Models.Conversion;
using Jellyfin.Plugin.Zooid.Models.Sources;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using Jellyfin.Plugin.Zooid.Services.Conversion;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.Links;

/// <summary>
/// Opens converted streams for the links users here play, and remembers each until it is long unused.
/// A converted stream has no size and is never cached, so nothing that compares or shares files sees it.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class LinkConversions
{
    /// <summary>The most streams a source's answer is taken for, since a real file is far inside it.</summary>
    internal const int MaxTracks = 64;

    private static readonly TimeSpan AskTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Kept = TimeSpan.FromHours(12);

    private readonly IPluginConfigurationManager _configManager;
    private readonly ILinkAccess _access;
    private readonly ISourceServerClientFactory _clientFactory;
    private readonly ILogger<LinkConversions> _logger;
    private readonly TimeProvider _time;
    private readonly IMediaSourceManager? _media;
    private readonly ConcurrentDictionary<string, (LinkConversion Conversion, DateTimeOffset At)> _open = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Initializes a new instance of the <see cref="LinkConversions"/> class.</summary>
    /// <param name="configManager">Says which format streams are asked for in.</param>
    /// <param name="access">Asks each server what it would stream.</param>
    /// <param name="clientFactory">Builds clients for other servers.</param>
    /// <param name="logger">Writes why an original is played in place of a converted stream.</param>
    /// <param name="time">Tells the time.</param>
    /// <param name="media">Reads what is inside a link's original.</param>
    public LinkConversions(IPluginConfigurationManager configManager, ILinkAccess access, ISourceServerClientFactory clientFactory, ILogger<LinkConversions> logger, TimeProvider time, IMediaSourceManager? media = null)
    {
        ArgumentNullException.ThrowIfNull(configManager);
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(clientFactory);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(time);
        _configManager = configManager;
        _access = access;
        _clientFactory = clientFactory;
        _logger = logger;
        _time = time;
        _media = media;
    }

    /// <summary>Gets a value indicating whether this server asks for converted streams.</summary>
    public bool Wanted => ConversionProfiles.StreamWishOf(_configManager.Configuration) is not null;

    /// <summary>Gets the ID of the media source a user's converted stream of a version plays from, which is never the version's own.</summary>
    /// <param name="versionId">The version.</param>
    /// <param name="userId">The user.</param>
    /// <returns>The ID, in the form Jellyfin compares.</returns>
    public static string IdFor(Guid versionId, Guid userId)
        => new Guid(SHA256.HashData(versionId.ToByteArray().Concat(userId.ToByteArray()).ToArray()).AsSpan(0, 16)).ToString("N", CultureInfo.InvariantCulture);

    /// <summary>
    /// Opens the best converted stream of a link: a copy another server holds in this server's format, or one made while it plays.
    /// The original plays when the best server has only that, and after any refusal or failure.
    /// </summary>
    /// <param name="link">The link.</param>
    /// <param name="itemId">The item the user plays.</param>
    /// <param name="versionId">The version the link is.</param>
    /// <param name="userId">The user.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The converted stream, or null when the original plays.</returns>
    public async Task<LinkConversion?> OpenAsync(LinkEntry link, Guid itemId, Guid versionId, Guid userId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(link);
        var id = IdFor(versionId, userId);
        var wish = ConversionProfiles.StreamWishOf(_configManager.Configuration);
        if (wish is not null && !link.IsSong)
        {
            try
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                limit.CancelAfter(AskTimeout);
                var offers = (await _access.CompareAsync(link, userId, wish, OriginalOf(link, versionId), limit.Token).ConfigureAwait(false)).ToList();

                // The server this user's stream already runs on counts that stream as work, and keeps it while nothing better than it turned up.
                if (Find(id) is { } open && offers.Find(o => o.Option.File == offers[0].Option.File && string.Equals(o.Route.ServerKey, open.Route.ServerKey, StringComparison.OrdinalIgnoreCase)) is { } same)
                {
                    offers.Remove(same);
                    offers.Insert(0, same);
                }

                foreach (var offer in offers)
                {
                    if (offer.Option.File == SourceFile.Original)
                    {
                        break;
                    }

                    var (stream, fits) = offer.Copy is { } copy ? (new ConvertedStreamAnswer { RunTimeTicks = copy.RunTimeTicks, Streams = copy.Streams }, false) : await AskAsync(link, offer.Route, wish, userId, limit.Token).ConfigureAwait(false);
                    if (fits)
                    {
                        break;
                    }

                    if (stream is not null)
                    {
                        // The copy is a file of its own, with its own size, so nothing takes it for the link's original.
                        var file = offer.Copy is null ? null : new LinkEntry(link.LinkPath, Path.ChangeExtension(link.CopiedPath, offer.Copy.Extension), offer.Copy.ItemId, offer.Route.ServerKey, offer.Copy.Size);
                        return Keep(new LinkConversion(id, link, itemId, versionId, userId, offer.Route, stream, file));
                    }
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogDebug("No server answered in time about a converted stream of {Path}, so the original plays", FormatUtilities.SanitizeForLog(link.LinkPath));
            }
        }

        _open.TryRemove(id, out _);
        return null;
    }

    /// <summary>Describes a link's original by the streams Jellyfin keeps for it.</summary>
    private ConversionSource? OriginalOf(LinkEntry link, Guid versionId)
        => _media?.GetMediaStreams(versionId) is { Count: > 0 } streams ? new ConversionSource(versionId, link.CopiedPath, false, streams, link.Size, TimeSpan.Zero) : null;

    /// <summary>Asks one server to convert a link while it plays. It answers with the stream, or says that the original fits or that it cannot now.</summary>
    private async Task<(ConvertedStreamAnswer? Stream, bool Fits)> AskAsync(LinkEntry link, LinkRoute route, ConversionWish wish, Guid userId, CancellationToken cancellationToken)
    {
        if (_configManager.Configuration.FindServer(route.ServerKey) is not { IsEnabled: true, IsConfigured: true } server || !Guid.TryParse(route.ItemId, out var item))
        {
            return (null, false);
        }

        try
        {
            using var client = _clientFactory.Create(server);
            var answer = await client.OpenConvertedStreamAsync(item, wish, LinkViewer.IdFor(server, userId), cancellationToken).ConfigureAwait(false);
            return answer?.StreamId is { Length: > 0 and <= 64 } stream && stream.All(char.IsAsciiHexDigit) && answer.RunTimeTicks > 0 && answer.Streams.Count is > 0 and <= MaxTracks
                ? (answer, false)
                : (null, answer?.Fits == true);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            _logger.LogDebug(ex, "'{Server}' did not convert the link {Path}", FormatUtilities.SanitizeForLog(server.DisplayName), FormatUtilities.SanitizeForLog(link.LinkPath));
            return (null, false);
        }
    }

    private LinkConversion Keep(LinkConversion opened)
    {
        var now = _time.GetUtcNow();
        foreach (var old in _open.Where(p => now - p.Value.At > Kept).Select(p => p.Key).ToList())
        {
            _open.TryRemove(old, out _);
        }

        _open[opened.Id] = (opened, now);
        return opened;
    }

    /// <summary>Forgets a user's converted stream of a version, so the original plays.</summary>
    /// <param name="versionId">The version.</param>
    /// <param name="userId">The user.</param>
    public void Close(Guid versionId, Guid userId) => _open.TryRemove(IdFor(versionId, userId), out _);

    /// <summary>Finds a converted stream by its media source, and keeps it while it is used.</summary>
    /// <param name="id">The media source's ID.</param>
    /// <returns>The stream, or null.</returns>
    public LinkConversion? Find(string? id)
    {
        if (id is null || !_open.TryGetValue(id, out var held))
        {
            return null;
        }

        _open[id] = (held.Conversion, _time.GetUtcNow());
        return held.Conversion;
    }

    /// <summary>Lists the converted streams open for an item.</summary>
    /// <param name="itemId">The item.</param>
    /// <returns>The streams, one for each user and version.</returns>
    public IReadOnlyList<LinkConversion> ForItem(Guid itemId)
        => _open.Values.Select(v => v.Conversion).Where(c => c.ItemId == itemId).ToList();
}
