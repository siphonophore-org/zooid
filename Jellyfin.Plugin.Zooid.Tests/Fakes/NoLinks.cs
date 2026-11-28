using Jellyfin.Plugin.Zooid.Services.Links;

namespace Jellyfin.Plugin.Zooid.Tests.Fakes;

/// <summary>
/// No path is a link, for tests where links do not matter, such as tests of the copy path.
/// </summary>
public sealed class NoLinks : ILinkRegistry
{
    /// <inheritdoc />
    public string? LinkPathFor(string copiedPath) => null;

    /// <inheritdoc />
    public string? CopiedPathFor(string linkPath) => null;
}
