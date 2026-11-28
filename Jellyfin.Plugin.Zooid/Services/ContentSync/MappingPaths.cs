using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.ContentSync;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using Jellyfin.Plugin.Zooid.Services.Database;
using Jellyfin.Plugin.Zooid.Utilities;
using Microsoft.Extensions.DependencyInjection;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.ContentSync;

/// <summary>
/// Turns a connection's file path into its path on this server, choosing and remembering the path of a split for each title folder,
/// so every file of one show or film stays together.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class MappingPaths
{
    private readonly TitlePlacementStore _placements;
    private readonly IPluginConfigurationManager _config;
    private readonly Func<string, (long Total, long Free)?> _room;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Dictionary<string, string>> _known = new(StringComparer.Ordinal);

    /// <summary>
    /// Initializes a new instance of the <see cref="MappingPaths"/> class.
    /// </summary>
    /// <param name="placements">Where each title folder of a split is.</param>
    /// <param name="config">Reads the minimum free space.</param>
    public MappingPaths(TitlePlacementStore placements, IPluginConfigurationManager config)
        : this(placements, config, DiskRoom)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="MappingPaths"/> class with a given way to read disk room.
    /// </summary>
    /// <param name="placements">Where each title folder of a split is.</param>
    /// <param name="config">Reads the minimum free space.</param>
    /// <param name="room">Reads a path's disk size and free bytes, or null when it cannot.</param>
    public MappingPaths(TitlePlacementStore placements, IPluginConfigurationManager config, Func<string, (long Total, long Free)?> room)
    {
        ArgumentNullException.ThrowIfNull(placements);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(room);
        _placements = placements;
        _config = config;
        _room = room;
    }

    /// <summary>
    /// Gets the key a mapping's placements are kept under.
    /// </summary>
    /// <param name="server">The connection's entry.</param>
    /// <param name="mapping">The library mapping.</param>
    /// <returns>The key.</returns>
    public static string KeyOf(SourceServer server, LibraryMapping mapping)
    {
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(mapping);
        return server.Key + "|" + mapping.SourceLibraryId + "|" + mapping.LocalLibraryId;
    }

    /// <summary>
    /// Gets a connection's file's path on this server. A split places a new title folder by its rule and keeps it there.
    /// </summary>
    /// <param name="server">The connection's entry.</param>
    /// <param name="mapping">The library mapping.</param>
    /// <param name="sourcePath">The file's path on the connection.</param>
    /// <param name="incomingBytes">The file's size, for choosing a path with room.</param>
    /// <returns>The path here, or null when a split has no path with room, so the title waits as No room.</returns>
    public string? LocalPathFor(SourceServer server, LibraryMapping mapping, string sourcePath, long incomingBytes = 0)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        ArgumentNullException.ThrowIfNull(sourcePath);
        var roots = mapping.LocalRoots();
        if (roots.Count <= 1)
        {
            return PathUtilities.TranslatePath(sourcePath, mapping.SourceRootFor(sourcePath), mapping.LocalRootPath);
        }

        var folder = PathPlacement.TitleFolder(mapping.SourceRootFor(sourcePath), sourcePath);
        if (folder is null)
        {
            return PathUtilities.TranslatePath(sourcePath, mapping.SourceRootFor(sourcePath), mapping.LocalRootPath);
        }

        var key = KeyOf(server, mapping);
        var known = _known.GetOrAdd(key, _placements.All);
        lock (known)
        {
            if (known.TryGetValue(folder, out var root) && roots.Contains(root, StringComparer.Ordinal))
            {
                return PathUtilities.TranslatePath(sourcePath, mapping.SourceRootFor(sourcePath), root);
            }

            var pick = PathPlacement.PickNew(mapping.SplitRule, Rooms(roots), incomingBytes);
            if (pick is null)
            {
                return null;
            }

            _placements.Set(key, folder, pick, null);
            known[folder] = pick;
            return PathUtilities.TranslatePath(sourcePath, mapping.SourceRootFor(sourcePath), pick);
        }
    }

    /// <summary>
    /// Forgets the placements read so far, so the next lookup reads them again, as after a folder moved.
    /// </summary>
    public void Forget() => _known.Clear();

    /// <summary>
    /// Gets where a connection's file could sit here: its path under each of the mapping's paths, without placing anything.
    /// </summary>
    /// <param name="mapping">The library mapping.</param>
    /// <param name="sourcePath">The file's path on the connection.</param>
    /// <returns>One path for each of the mapping's paths.</returns>
    public static IEnumerable<string> CandidatePaths(LibraryMapping mapping, string sourcePath)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        ArgumentNullException.ThrowIfNull(sourcePath);
        return mapping.LocalRoots().Select(root => PathUtilities.TranslatePath(sourcePath, mapping.SourceRootFor(sourcePath), root));
    }

    /// <summary>
    /// Gets the path a local file has on the connection, from whichever of the mapping's paths it sits under, in the
    /// connection's separators, under the mapping's first folder there.
    /// </summary>
    /// <param name="mapping">The library mapping.</param>
    /// <param name="localPath">The file's path here.</param>
    /// <returns>The path on the connection, or null when the file is under none of the mapping's paths.</returns>
    public static string? SourcePathFor(LibraryMapping mapping, string? localPath)
    {
        var paths = SourcePathsFor(mapping, localPath);
        return paths.Count > 0 ? paths[0] : null;
    }

    /// <summary>
    /// Gets every path a local file could have on the connection: one under each folder there the mapping takes, the
    /// first folder first, in the connection's separators. A file here does not say which of them it came from.
    /// </summary>
    /// <param name="mapping">The library mapping.</param>
    /// <param name="localPath">The file's path here.</param>
    /// <returns>The paths on the connection, none when the file is under none of the mapping's paths.</returns>
    public static IReadOnlyList<string> SourcePathsFor(LibraryMapping mapping, string? localPath)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        if (string.IsNullOrEmpty(localPath) || RootOf(mapping, localPath) is not { } root)
        {
            return Array.Empty<string>();
        }

        return mapping.SourceRoots().Select(sourceRoot =>
        {
            // The connection looks the file up by its own separators.
            var path = PathUtilities.TranslatePath(localPath, root, sourceRoot);
            var backslashed = sourceRoot.Contains('\\', StringComparison.Ordinal) && !sourceRoot.Contains('/', StringComparison.Ordinal);
            return backslashed ? path.Replace('/', '\\') : path.Replace('\\', '/');
        }).ToList();
    }

    /// <summary>
    /// Gets which of a mapping's paths a local file sits under.
    /// </summary>
    /// <param name="mapping">The library mapping.</param>
    /// <param name="localPath">The file's path here.</param>
    /// <returns>The path, or null when the file is under none of them.</returns>
    public static string? RootOf(LibraryMapping mapping, string localPath)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        ArgumentNullException.ThrowIfNull(localPath);
        return PathContainment.FirstRootUnder(localPath, mapping.LocalRoots());
    }

    /// <summary>
    /// Checks whether a local path sits under any of a mapping's paths.
    /// </summary>
    /// <param name="mapping">The library mapping.</param>
    /// <param name="localPath">The path here.</param>
    /// <returns><c>true</c> when it is under one of them.</returns>
    public static bool IsUnderAny(LibraryMapping mapping, string? localPath)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        return !string.IsNullOrEmpty(localPath) && PathContainment.IsUnderAny(localPath, mapping.LocalRoots());
    }

    /// <summary>
    /// Gets the room on each of a split's paths, less the minimum free space.
    /// </summary>
    /// <param name="roots">The paths.</param>
    /// <returns>Each path's room.</returns>
    public IReadOnlyList<PathRoom> Rooms(IReadOnlyList<string> roots)
    {
        ArgumentNullException.ThrowIfNull(roots);
        var keep = Math.Max(0, _config.Configuration.MinimumFreeDiskSpaceGb) * 1_000_000_000L;
        return roots.Select(root => _room(root) is { } r ? new PathRoom(root, r.Total, r.Free - keep) : new PathRoom(root, 0, 0)).ToList();
    }

    private static (long Total, long Free)? DiskRoom(string path)
    {
        try
        {
            var existing = path;
            while (!Directory.Exists(existing) && Path.GetDirectoryName(existing) is { } parent && parent != existing)
            {
                existing = parent;
            }

            var drive = new DriveInfo(existing);
            return DiskSpace.TryGetFreeBytes(existing, out var free) ? (drive.TotalSize, free) : null;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
