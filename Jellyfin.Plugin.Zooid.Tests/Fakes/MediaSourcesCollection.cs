using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Fakes;

/// <summary>
/// Groups the tests that set Jellyfin's one media source manager, so none reads the tracks another set.
/// </summary>
[CollectionDefinition(Name)]
public sealed class MediaSourcesCollection
{
    /// <summary>The collection's name.</summary>
    public const string Name = "Media sources";
}
