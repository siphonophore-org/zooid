using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Microsoft.Kiota.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Clients;

/// <summary>
/// Image reads must tell "the source has none" from "the source could not be read", since callers clear what is here on the first.
/// </summary>
public sealed class SourceServerClientImagesTests
{
    private static readonly Guid Id = Guid.Parse("cccccccccccccccccccccccccccccccc");

    /// <summary>
    /// An item's images are listed, and any failure returns null.
    /// True: a failed listing is told apart from an item with no images.
    /// False: a failed listing would read as every image removed.
    /// </summary>
    [Fact]
    public async Task GetItemImageInfoAsync_ListOrFailure_ReturnsImagesOrNull()
    {
        var path = "/Items/" + Id + "/Images";
        using var answering = new ClientStubServer().OnJson(path, "[{\"ImageType\":\"Primary\",\"Width\":10,\"Height\":20,\"Size\":99},{\"ImageType\":\"Backdrop\",\"ImageIndex\":1}]").Client();
        using var refusing = new ClientStubServer().OnStatus(path, HttpStatusCode.InternalServerError).Client();

        var images = await answering.GetItemImageInfoAsync(Id);
        var failed = await refusing.GetItemImageInfoAsync(Id);

        Assert.Equal(2, images!.Count);
        Assert.Equal(10, images[0].Width);
        Assert.Equal(1, images[1].ImageIndex);
        Assert.Null(failed);
    }

    /// <summary>
    /// The image size comes from a HEAD request to the image, with its index when it has one.
    /// True: a replaced image is seen by its new size without downloading it.
    /// False: the wrong image of a type would be measured, or the whole image downloaded to measure it.
    /// </summary>
    [Theory]
    [InlineData(null, "/Images/Backdrop")]
    [InlineData(0, "/Images/Backdrop/0")]
    [InlineData(3, "/Images/Backdrop/3")]
    public async Task GetItemImageContentLengthAsync_Image_SendsHeadAndReturnsTheLength(int? index, string expectedSuffix)
    {
        var server = new ClientStubServer().On("/Items/" + Id + expectedSuffix, _ => Bytes(new byte[1234]));
        using var client = server.Client();

        var length = await client.GetItemImageContentLengthAsync(Id, "Backdrop", index);

        Assert.Equal(1234, length);
        Assert.Equal(HttpMethod.Head, Assert.Single(server.Seen).Method);
    }

    /// <summary>
    /// A refused or failed HEAD answers null, and a missing image type is refused.
    /// True: an unreadable size is unknown, not zero.
    /// False: a failed request would read as an empty image.
    /// </summary>
    [Fact]
    public async Task GetItemImageContentLengthAsync_Failures_ReturnNull()
    {
        using var none = new ClientStubServer().Client();
        using var broken = new ClientStubServer().OnThrow("/Items/" + Id + "/Images/Primary", new HttpRequestException("down")).Client();

        Assert.Null(await none.GetItemImageContentLengthAsync(Id, "Primary", null));
        Assert.Null(await broken.GetItemImageContentLengthAsync(Id, "Primary", null));
        await Assert.ThrowsAsync<ArgumentNullException>(() => none.GetItemImageContentLengthAsync(Id, null!, null));
    }

    /// <summary>
    /// An item image comes back with its content type, and "image/jpeg" when the source names none.
    /// True: the image is saved with the right extension.
    /// False: an image without a declared type could not be saved.
    /// </summary>
    [Theory]
    [InlineData("image/png", "image/png")]
    [InlineData(null, "image/jpeg")]
    public async Task DownloadItemImageAsync_Found_ReturnsStreamAndContentType(string? sentType, string expectedType)
    {
        var server = new ClientStubServer().On("/Items/" + Id + "/Images/Primary/2", _ => Bytes(new byte[] { 9, 8 }, sentType));
        using var client = server.Client();

        var (stream, contentType) = await client.DownloadItemImageAsync(Id, "Primary", 2);

        await using (stream)
        {
            using var copy = new MemoryStream();
            await stream!.CopyToAsync(copy);
            Assert.Equal(new byte[] { 9, 8 }, copy.ToArray());
        }

        Assert.Equal(expectedType, contentType);
    }

    /// <summary>
    /// A refused or failed image download answers two nulls, and a cancelled one throws.
    /// True: one bad image is skipped and the rest of the item still syncs.
    /// False: one missing image would fail the whole item.
    /// </summary>
    [Fact]
    public async Task DownloadItemImageAsync_Failures_ReturnNullsAndCancellationThrows()
    {
        using var none = new ClientStubServer().Client();
        using var broken = new ClientStubServer().OnThrow("/Items/" + Id + "/Images/Logo", new HttpRequestException("down")).Client();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        Assert.Equal((null, null), await none.DownloadItemImageAsync(Id, "Logo", null));
        Assert.Equal((null, null), await broken.DownloadItemImageAsync(Id, "Logo", null));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => none.DownloadItemImageAsync(Id, "Logo", null, cancelled.Token));
        await Assert.ThrowsAsync<ArgumentNullException>(() => none.DownloadItemImageAsync(Id, null!, null));
    }

    /// <summary>
    /// The primary image is asked from the user route or the item route, scaled to the height.
    /// True: the dashboard shows a user's picture for a user and a poster for an item.
    /// False: a user id would be sent to the item route and answer 404.
    /// </summary>
    [Theory]
    [InlineData(true, "/Users/")]
    [InlineData(false, "/Items/")]
    public async Task OpenPrimaryImageAsync_UserOrItem_AsksTheMatchingRoute(bool user, string route)
    {
        var server = new ClientStubServer();
        using var client = server.Client();

        using var response = await client.OpenPrimaryImageAsync(Id, user, 120);

        var sent = Assert.Single(server.Seen);
        Assert.Equal(route + Id + "/Images/Primary", sent.Path);
        Assert.Equal("?maxHeight=120", sent.Query);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private static HttpResponseMessage Bytes(byte[] bytes, string? contentType = null)
    {
        var content = new ByteArrayContent(bytes);
        if (contentType is not null)
        {
            content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        }

        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }
}
