using Jellyfin.Plugin.Zooid.Models.Queue;
using Jellyfin.Plugin.Zooid.Services.Queue;
using Jellyfin.Plugin.Zooid.Utilities;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Queue;

/// <summary>
/// A hint's reason names its sync type as kept text, so each reader sees the name in their own language.
/// </summary>
public sealed class HintTextTests
{
    /// <summary>
    /// Each sync type reads as the name the pages give it, and an unknown one as its plain name.
    /// True: a reason about a sync type reads the same as the pages.
    /// False: a reason would show an enum name, or throw on a kind this build does not know.
    /// </summary>
    /// <param name="kind">The sync type.</param>
    /// <param name="expected">The name it reads as.</param>
    [Theory]
    [InlineData(HintKind.Content, "Content")]
    [InlineData(HintKind.Metadata, "Metadata")]
    [InlineData(HintKind.People, "People")]
    [InlineData((HintKind)42, "42")]
    public void Kind_ReadsAsItsName(HintKind kind, string expected)
    {
        Assert.Equal(expected, ReasonText.English(HintText.Kind(kind)));
    }
}
