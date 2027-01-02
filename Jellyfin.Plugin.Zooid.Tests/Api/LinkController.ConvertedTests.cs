using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.Peer;
using Jellyfin.Plugin.Zooid.Models.Sources;
using Jellyfin.Plugin.Zooid.Services.Links;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Api;

/// <summary>A converted stream is read only by this server, with the link's secret, while its user may play it.</summary>
public sealed partial class LinkControllerTests
{
    private static async Task<(ConvertedLink Film, LinkConversion Open)> Converted(Guid user)
    {
        var film = new ConvertedLink();
        return (film, (await film.Conversions.OpenAsync(film.Link, Guid.NewGuid(), Guid.NewGuid(), user, CancellationToken.None))!);
    }

    /// <summary>
    /// A wrong secret, another machine, another link, an unknown stream, and a user with no permission left read a stream.
    /// True: each is refused, and the source is asked for nothing.
    /// False: a film could be read by someone its source never allowed.
    /// </summary>
    [Fact]
    public async Task Converted_Refuses()
    {
        var user = Guid.NewGuid();
        var (film, open) = await Converted(user);
        var files = Files();
        var (secret, id) = (SecretOf(files, film.Link.LinkId), film.Link.LinkId);
        var asked = film.Asked.Count;
        var controller = Controller(files);

        Assert.Equal(403, Assert.IsType<StatusCodeResult>(controller.ConvertedManifest(id, open.Id, secret, film.Conversions)).StatusCode);

        _grants.Grant(id, user);
        Assert.Equal(403, Assert.IsType<StatusCodeResult>(controller.ConvertedManifest(id, open.Id, "wrong", film.Conversions)).StatusCode);
        Assert.IsType<NotFoundResult>(controller.ConvertedManifest(id, "other", secret, film.Conversions));
        Assert.IsType<NotFoundResult>(controller.ConvertedManifest("bbbb", open.Id, SecretOf(files, "bbbb"), film.Conversions));
        controller.HttpContext.Connection.RemoteIpAddress = IPAddress.Parse("192.168.1.9");
        Assert.Equal(403, Assert.IsType<StatusCodeResult>(await controller.ConvertedSegment(id, open.Id, 0, 0, secret, film.Conversions, film.Clients, film.Config)).StatusCode);

        Assert.Equal(asked, film.Asked.Count);
    }

    /// <summary>
    /// A user who may play reads the list and a segment, then the source has no such segment, and then goes away.
    /// True: the bytes pass through as they are, and a failure is a status ffmpeg understands.
    /// False: playback would hang or show an error page as film.
    /// </summary>
    [Fact]
    public async Task Converted_StreamsFromTheSource()
    {
        var user = Guid.NewGuid();
        var (film, open) = await Converted(user);
        var files = Files();
        var (secret, id) = (SecretOf(files, film.Link.LinkId), film.Link.LinkId);
        _grants.Grant(id, user);
        var controller = Controller(files);
        using var body = new MemoryStream();
        controller.Response.Body = body;

        Assert.Equal(DashManifest.ContentType, Assert.IsType<ContentResult>(controller.ConvertedManifest(id, open.Id, secret, film.Conversions)).ContentType);
        film.Answer = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) };
        Assert.IsType<EmptyResult>(await controller.ConvertedSegment(id, open.Id, 1, 40, secret, film.Conversions, film.Clients, film.Config));
        Assert.Equal(new byte[] { 1, 2, 3 }, body.ToArray());
        Assert.Contains($"/ConvertedStream/{ConvertedLink.StreamId}/1/40?viewerId=", film.Asked[^1], StringComparison.Ordinal);

        film.Answer = _ => new HttpResponseMessage(HttpStatusCode.NotFound);
        Assert.Equal(404, Assert.IsType<StatusCodeResult>(await controller.ConvertedSegment(id, open.Id, 0, 9999, secret, film.Conversions, film.Clients, film.Config)).StatusCode);
        film.Answer = _ => throw new HttpRequestException("gone");
        Assert.Equal(502, Assert.IsType<StatusCodeResult>(await controller.ConvertedSegment(id, open.Id, 0, 1, secret, film.Conversions, film.Clients, film.Config)).StatusCode);
    }

    /// <summary>
    /// A converted stream is a copy another server holds, then one made while it plays. Each is read at the other's route.
    /// True: the copy answers only at the file route, only with permission for the copy itself, and has no list of parts.
    /// False: ffmpeg would read a list that does not exist, or a copy could be read after its server took the permission back.
    /// </summary>
    [Fact]
    public async Task ConvertedCopy_IsReadAsAFileOnly()
    {
        var user = Guid.NewGuid();
        var (film, made) = await Converted(user);
        var files = Files();
        var (secret, id) = (SecretOf(files, film.Link.LinkId), film.Link.LinkId);
        _grants.Grant(id, user);
        var controller = Controller(files);
        Assert.IsType<NotFoundResult>(await controller.ConvertedCopy(id, made.Id, secret, film.Conversions));

        film.Offers = [film.Offer("c", SourceFile.MatchingCopy, new LinkCopyOffer { ItemId = new string('d', 32), Size = 3, Extension = ".mp4", RunTimeTicks = 50, Streams = film.Stream.Streams })];
        var copy = (await film.Conversions.OpenAsync(film.Link, Guid.NewGuid(), Guid.NewGuid(), user, CancellationToken.None))!;

        Assert.IsType<NotFoundResult>(controller.ConvertedManifest(id, copy.Id, secret, film.Conversions));
        Assert.IsType<NotFoundResult>(await controller.ConvertedSegment(id, copy.Id, 0, 0, secret, film.Conversions, film.Clients, film.Config));
        Assert.Equal(403, Assert.IsType<StatusCodeResult>(await controller.ConvertedCopy(id, copy.Id, "wrong", film.Conversions)).StatusCode);
        Assert.Equal(403, Assert.IsType<StatusCodeResult>(await controller.ConvertedCopy(id, copy.Id, secret, film.Conversions)).StatusCode);
    }
}
