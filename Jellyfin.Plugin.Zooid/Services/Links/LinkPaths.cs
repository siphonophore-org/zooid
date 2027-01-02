using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Jellyfin.Plugin.Zooid.Utilities;
using Jellyfin.Sdk.Generated.Models;
using MediaBrowser.Controller.Entities;

namespace Jellyfin.Plugin.Zooid.Services.Links;

/// <summary>Paths of links and of the copies they stand in for.</summary>
public static class LinkPaths
{
    /// <summary>The extension of a link, with its dot.</summary>
    public const string Extension = ".strm";

    /// <summary>The extensions of the files linked as songs, none of which Jellyfin reads as a video.</summary>
    private static readonly HashSet<string> SongExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".aac", ".aif", ".aiff", ".alac", ".ape", ".dsf", ".flac", ".m4a", ".mka", ".mp2", ".mp3", ".mpc", ".oga", ".ogg", ".opus", ".wav", ".wma", ".wv"
    };

    /// <summary>Whether a file a link stands in for is a song, told by its extension, so a row and its link always agree.</summary>
    /// <param name="path">The file's path on the source, or the path its copy would have.</param>
    /// <returns><c>true</c> for a song, and <c>false</c> for a video or no path.</returns>
    public static bool IsSong(string? path)
        => !string.IsNullOrEmpty(path) && SongExtensions.Contains(Path.GetExtension(path));

    /// <summary>Whether a source item is a song that can be held as a link in a Music library here.</summary>
    /// <param name="item">The source item to judge, or null.</param>
    /// <returns><c>true</c> when it is such a song.</returns>
    public static bool IsLinkableSong(BaseItemDto? item)
        => item?.Type is BaseItemDto_Type.Audio && IsSong(item.Path);

    /// <summary>
    /// Whether a source item can be held as a link, which video and songs can. Jellyfin serves an
    /// audiobook's .strm as a plain file, which would hand a player the link's secret. A song
    /// streams from <see cref="LinkSongSource"/>, and Jellyfin reads a .strm as a song only in a Music library, so a song also needs one here.
    /// </summary>
    /// <param name="item">The source item to judge, or null.</param>
    /// <param name="musicLibrary">Whether the library here that would hold the link is a Music library.</param>
    /// <returns><c>true</c> when it can be a link.</returns>
    public static bool CanLink(BaseItemDto item, bool musicLibrary = false)
        => IsVideo(item) || (musicLibrary && IsLinkableSong(item));

    /// <summary>Whether a source item is a kind of video that can be a link.</summary>
    private static bool IsVideo(BaseItemDto? item)
        => item?.Type is BaseItemDto_Type.Movie
            or BaseItemDto_Type.Episode
            or BaseItemDto_Type.Video
            or BaseItemDto_Type.MusicVideo
            or BaseItemDto_Type.Trailer;

    /// <summary>
    /// The other versions of a source film or episode, such as a 1080p file beside a 4K one, each as
    /// an item of its own with that version's id, path, and size. A Link library mapping links every
    /// version so a user the source refuses one can play another, and copies are made of the first only.
    /// </summary>
    /// <param name="item">The source item, as Jellyfin lists it.</param>
    /// <returns>One item per further version held as a file.</returns>
    public static IEnumerable<BaseItemDto> OtherVersions(BaseItemDto item)
    {
        if (item?.MediaSources is not { Count: > 1 } sources || !CanLink(item))
        {
            yield break;
        }

        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Versions differing only by extension share one .strm, so the first wins.
        if (LinkPathFor(item.Path) is { } own)
        {
            taken.Add(own);
        }

        foreach (var source in sources)
        {
            if (source is null
                || !Guid.TryParse(source.Id, out var versionId)
                || versionId == item.Id
                || string.IsNullOrEmpty(source.Path)
                || string.Equals(source.Path, item.Path, StringComparison.OrdinalIgnoreCase)
                || source.IsRemote == true
                || LinkPathFor(source.Path) is not { } link
                || !taken.Add(link))
            {
                continue;
            }

            yield return new BaseItemDto
            {
                Id = versionId,
                Name = item.Name,
                Type = item.Type,
                Path = source.Path,
                DateCreated = item.DateCreated,
                MediaSources = new List<MediaSourceInfo> { source }
            };
        }
    }

    /// <summary>
    /// Where a link for <paramref name="copiedPath"/> would sit, or null when the path has no extension
    /// to swap or is already a .strm.
    /// </summary>
    /// <param name="copiedPath">The path the copy would have, or null.</param>
    /// <returns>The link's path, or null.</returns>
    public static string? LinkPathFor(string? copiedPath)
    {
        if (string.IsNullOrEmpty(copiedPath))
        {
            return null;
        }

        var extension = Path.GetExtension(copiedPath);
        return string.IsNullOrEmpty(extension) || extension.Equals(Extension, StringComparison.OrdinalIgnoreCase)
            ? null
            : Path.ChangeExtension(copiedPath, Extension);
    }

    /// <summary>
    /// The path a full copy would have where a link row's .strm sits, the .strm path with the source
    /// file's extension, or null when the row has no local path.
    /// </summary>
    /// <param name="row">The row of the link whose copy path is wanted.</param>
    /// <returns>The copy's path, or null.</returns>
    public static string? CopiedPathOf(Models.ContentSync.SyncItem row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return string.IsNullOrEmpty(row.LocalPath) ? null : Path.ChangeExtension(row.LocalPath, Path.GetExtension(row.SourcePath));
    }

    /// <summary>
    /// Says whether a converted copy stands in for the original at a path. A copy converted for this server stands in for the exact file it was made from.
    /// One taken from a server that holds it has an original in another container, so it stands in for any file of the same name and kind.
    /// </summary>
    /// <param name="row">The row of a converted copy.</param>
    /// <param name="originalPath">Where the original would sit here.</param>
    /// <returns><c>true</c> when it does.</returns>
    public static bool StandsInFor(Models.ContentSync.SyncItem row, string originalPath)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(originalPath);
        if (!row.IsConverted || string.IsNullOrEmpty(row.LocalPath) || originalPath.EndsWith(Extension, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return row.ConvertedForHere
            ? string.Equals(CopiedPathOf(row), originalPath, StringComparison.Ordinal)
            : IsSong(row.LocalPath) == IsSong(originalPath) && string.Equals(StemOf(row.LocalPath), StemOf(originalPath), StringComparison.Ordinal);
    }

    /// <summary>Gets a path without its extension.</summary>
    /// <param name="path">The path.</param>
    /// <returns>The path up to the last dot of its file name.</returns>
    public static string StemOf(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return path[..^Path.GetExtension(path).Length];
    }

    /// <summary>
    /// The path a table row records for a local item. A link records the path its copy would have, the
    /// same path a refresh translates from the source, so rows from either agree on which file they cover.
    /// </summary>
    /// <param name="localPath">The local item's path.</param>
    /// <param name="links">Tells which paths are this server's links.</param>
    /// <returns>The path the row records.</returns>
    public static string RowPathFor(string localPath, ILinkRegistry links)
    {
        ArgumentNullException.ThrowIfNull(links);
        return links.CopiedPathFor(localPath) ?? localPath;
    }

    /// <summary>
    /// Adds each link in <paramref name="index"/> again under the path its copy would have, so a source
    /// path translated to this server finds it. An alias never replaces a path already in the index, so
    /// a real file always wins over a link standing in for the same name.
    /// </summary>
    /// <param name="index">The index of local items by path.</param>
    /// <param name="links">Tells which paths are this server's links.</param>
    public static void AddAliases(Dictionary<string, BaseItem> index, ILinkRegistry links)
    {
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(links);
        foreach (var (path, item) in index.ToList())
        {
            if (links.CopiedPathFor(path) is { } copied)
            {
                index.TryAdd(copied, item);
            }
        }
    }
}
