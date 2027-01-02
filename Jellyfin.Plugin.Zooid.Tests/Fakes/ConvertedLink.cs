using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Configuration;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.Conversion;
using Jellyfin.Plugin.Zooid.Services.Conversion;
using Jellyfin.Plugin.Zooid.Models.Links;
using Jellyfin.Plugin.Zooid.Models.Peer;
using Jellyfin.Plugin.Zooid.Models.Sources;
using Jellyfin.Plugin.Zooid.Services.Links;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jellyfin.Plugin.Zooid.Tests.Fakes;

/// <summary>A link whose source converts streams, with a stand-in for the source's answers.</summary>
internal sealed class ConvertedLink
{
    /// <summary>The ID of the stream the source opens.</summary>
    public const string StreamId = "abcdef0123456789";

    /// <summary>Initializes a new instance of the <see cref="ConvertedLink"/> class, for a server whose players read AVC and AAC in MP4.</summary>
    /// <param name="use">What this server asks to have converted.</param>
    public ConvertedLink(ConversionUse use = ConversionUse.Streams)
    {
        Config = new FakeConfigManager(new PluginConfiguration
        {
            EnableContentSync = true,
            ConversionUse = use,
            Servers = { new SourceServer { Key = "a", Name = "a", Url = "http://a", IsEnabled = true, Identity = new ConnectionIdentity { Accepted = true } } }
        }.AsCompatible());
        Handler = new StubHandler(request =>
        {
            Asked.Add(request.RequestUri!.PathAndQuery);
            return Answer!(request);
        });
        Clients = new LinkStubClientFactory(Handler);
        Access = new Offering(this);
        Conversions = new LinkConversions(Config, Access, Clients, NullLogger<LinkConversions>.Instance, Time);
        Answer = _ => Json(Stream);
    }

    /// <summary>Gets this server's settings.</summary>
    public FakeConfigManager Config { get; }

    /// <summary>Gets the clock.</summary>
    public ManualTimeProvider Time { get; } = new();

    /// <summary>Gets the connection to the source.</summary>
    public StubHandler Handler { get; }

    /// <summary>Gets the clients over that connection.</summary>
    public LinkStubClientFactory Clients { get; }

    /// <summary>Gets the paths asked of the source, in order.</summary>
    public List<string> Asked { get; } = new();

    /// <summary>Gets or sets what the source answers.</summary>
    public Func<HttpRequestMessage, HttpResponseMessage> Answer { get; set; }

    /// <summary>Gets what says which servers could stream the link.</summary>
    public ILinkAccess Access { get; }

    /// <summary>Gets or sets what the servers would stream, best first. The link's own server converts it unless told otherwise.</summary>
    public IReadOnlyList<LinkOffer>? Offers { get; set; }

    /// <summary>Gets the converted streams of this server.</summary>
    public LinkConversions Conversions { get; }

    /// <summary>Gets the link, whose file is on server a.</summary>
    public LinkEntry Link { get; } = new("/media/Film.strm", "/media/Film.mkv", "cccccccccccccccccccccccccccccccc", "a", 900);

    /// <summary>Gets the stream the source opens: a picture and two sound tracks.</summary>
    public ConvertedStreamAnswer Stream { get; } = new()
    {
        StreamId = StreamId,
        RunTimeTicks = TimeSpan.FromMinutes(90).Ticks,
        Streams =
        [
            new MediaStream { Type = MediaStreamType.Video, Index = 0, Codec = "h264", Width = 1920, Height = 1080, BitRate = 4_000_000, Path = "/not/ours" },
            new MediaStream { Type = MediaStreamType.Audio, Index = 1, Codec = "aac", Channels = 2, BitRate = 192_000 },
            new MediaStream { Type = MediaStreamType.Audio, Index = 2, Codec = "aac", Channels = 6, BitRate = 384_000 }
        ]
    };

    /// <summary>Describes what a server would stream.</summary>
    /// <param name="key">The server's key.</param>
    /// <param name="file">What it would stream.</param>
    /// <param name="copy">The converted copy it holds, or null.</param>
    /// <returns>The offer.</returns>
    public LinkOffer Offer(string key, SourceFile file, LinkCopyOffer? copy = null)
        => new(new SourceOption(key, ReaderRating.Medium, 0, key == "a", File: file), new LinkRoute(key, copy?.ItemId ?? Link.LinkId), copy);

    /// <summary>Builds a JSON answer.</summary>
    /// <param name="value">The body.</param>
    /// <returns>The answer.</returns>
    public static HttpResponseMessage Json(object value)
        => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };

    /// <summary>Answers with the offers the test set.</summary>
    private sealed class Offering(ConvertedLink film) : ILinkAccess
    {
        public Task<LinkChoice> ChooseAsync(LinkEntry link, Guid? userId, IReadOnlyCollection<string>? skip, CancellationToken cancellationToken)
            => Task.FromResult(new LinkChoice(LinkFallback.PrimaryOf(link), null));

        public Task<LinkChoice> ChooseForDownloadAsync(LinkEntry link, Guid userId, IReadOnlyCollection<string>? skip, CancellationToken cancellationToken)
            => ChooseAsync(link, userId, skip, cancellationToken);

        public Task<IReadOnlyList<LinkOffer>> CompareAsync(LinkEntry link, Guid userId, ConversionWish wish, ConversionSource? original, CancellationToken cancellationToken)
            => Task.FromResult(film.Offers ?? [film.Offer("a", SourceFile.Convertible)]);
    }
}
