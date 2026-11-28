using System;
using System.Text;
using System.Text.Json;
using Jellyfin.Plugin.Zooid.Services.Clients;
using Jellyfin.Sdk.Generated.Models;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Clients;

/// <summary>
/// JSON in Jellyfin's own shape parses into the SDK's models, whichever way an ID is written.
/// </summary>
public sealed class JellyfinJsonTests
{
    private static readonly Guid Id = Guid.Parse("0123456789abcdef0123456789abcdef");

    /// <summary>
    /// An ID written without dashes, as Jellyfin writes it, or with them, reads as the same ID, nested IDs too.
    /// True: items a connected server lists keep their IDs.
    /// False: every item would arrive with no ID and be skipped or misread as gone.
    /// </summary>
    [Theory]
    [InlineData("N")]
    [InlineData("D")]
    public void Object_IdInEitherForm_IsRead(string format)
    {
        var json = "{\"Items\":[{\"Id\":\"" + Id.ToString(format) + "\",\"ParentId\":\"" + Id.ToString(format) + "\",\"Type\":\"Movie\"}],\"TotalRecordCount\":1}";

        var page = JellyfinJson.Object(Encoding.UTF8.GetBytes(json), BaseItemDtoQueryResult.CreateFromDiscriminatorValue);

        var item = Assert.Single(page!.Items!);
        Assert.Equal((Id, Id, BaseItemDto_Type.Movie), (item.Id, item.ParentId, item.Type));
        Assert.Equal(1, page.TotalRecordCount);
    }

    /// <summary>
    /// A list parses into each model, an empty list into none, and a blank ID reads as no usable ID.
    /// True: a library list or image list reads whole, and a blank ID never throws.
    /// False: one item with no ID would fail the whole list.
    /// </summary>
    [Fact]
    public void List_Entries_AreEachRead()
    {
        var json = "[{\"Name\":\"Movies\",\"ItemId\":\"lib\"},{\"Name\":\"Shows\"}]";

        var folders = JellyfinJson.List(Encoding.UTF8.GetBytes(json), VirtualFolderInfo.CreateFromDiscriminatorValue);
        var none = JellyfinJson.List(Encoding.UTF8.GetBytes("[]"), VirtualFolderInfo.CreateFromDiscriminatorValue);
        var blank = JellyfinJson.Object(Encoding.UTF8.GetBytes("{\"Id\":\"\"}"), BaseItemDto.CreateFromDiscriminatorValue);

        Assert.Equal(new[] { "Movies", "Shows" }, folders.ConvertAll(f => f.Name));
        Assert.Empty(none);
        Assert.True(blank!.Id is null || blank.Id == Guid.Empty);
    }

    /// <summary>
    /// Bytes that are not JSON throw.
    /// True: a broken answer fails the read instead of reading as nothing.
    /// False: a broken answer would read as an empty page and look like files removed.
    /// </summary>
    [Fact]
    public void Object_NotJson_Throws()
    {
        Assert.ThrowsAny<JsonException>(() => JellyfinJson.Object(Encoding.UTF8.GetBytes("<html>"), BaseItemDto.CreateFromDiscriminatorValue));
    }
}
