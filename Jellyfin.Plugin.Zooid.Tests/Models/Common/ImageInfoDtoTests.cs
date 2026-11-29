using Jellyfin.Plugin.Zooid.Models.Common;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Models.Common;

/// <summary>
/// A new image starts empty, so a sparse manifest entry reads without a null.
/// </summary>
public sealed class ImageInfoDtoTests
{
    /// <summary>
    /// A new image has an empty type, no tag, and zero for every number.
    /// True: a manifest entry with a field left out reads as empty, not as a null type.
    /// False: reading the type of a sparse manifest entry would throw.
    /// </summary>
    [Fact]
    public void Constructor_NoValues_StartsEmpty()
    {
        var image = new ImageInfoDto();

        Assert.Equal(string.Empty, image.ImageType);
        Assert.Null(image.Tag);
        Assert.Equal(0, image.ImageIndex);
        Assert.Equal(0L, image.Size);
    }
}
