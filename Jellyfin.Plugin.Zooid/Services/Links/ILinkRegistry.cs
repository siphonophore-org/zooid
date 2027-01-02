namespace Jellyfin.Plugin.Zooid.Services.Links;

/// <summary>
/// This server's links, the .strm files Zooid wrote in place of a full copy. A link sits where the
/// copy would have gone with only the extension changed, and a .strm the user made is never a link.
/// </summary>
public interface ILinkRegistry
{
    /// <summary>
    /// The link or converted copy standing in for a file that would sit at <paramref name="copiedPath"/>, or null.
    /// </summary>
    /// <param name="copiedPath">The path the copy would have.</param>
    /// <returns>The path of what stands in for it, or null.</returns>
    string? LinkPathFor(string copiedPath);

    /// <summary>
    /// The path a full copy would have where <paramref name="linkPath"/> sits, with the source file's
    /// extension, or null when <paramref name="linkPath"/> is neither a link nor a copy converted for this server.
    /// </summary>
    /// <param name="linkPath">The path of the link or converted copy.</param>
    /// <returns>The copy's path, or null.</returns>
    string? CopiedPathFor(string linkPath);

    /// <summary>
    /// The link at <paramref name="linkPath"/>, or null when that path is not one of this server's links.
    /// </summary>
    /// <param name="linkPath">The path to look up.</param>
    /// <returns>The link, or null.</returns>
    LinkEntry? Find(string linkPath) => null;

    /// <summary>Forgets what was read, so a link just written or removed is seen on the next lookup.</summary>
    void Invalidate()
    {
    }
}
