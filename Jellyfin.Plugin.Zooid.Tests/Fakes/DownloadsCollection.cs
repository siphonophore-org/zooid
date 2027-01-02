using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Fakes;

/// <summary>
/// Groups the tests that download, which share one set of circuit breakers, so none drops the breaker another opened.
/// </summary>
[CollectionDefinition(Name)]
public sealed class DownloadsCollection
{
    /// <summary>The collection's name.</summary>
    public const string Name = "Downloads";
}
