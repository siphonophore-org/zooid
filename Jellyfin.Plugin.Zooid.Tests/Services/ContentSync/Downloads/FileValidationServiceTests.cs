using System;
using System.Collections.Generic;
using System.IO;
using Jellyfin.Plugin.Zooid.Configuration;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.ContentSync;
using Jellyfin.Plugin.Zooid.Services.ContentSync.Downloads;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.ContentSync.Downloads;

/// <summary>
/// Boundary checks that stand between the deletion pipeline and files outside
/// the user's libraries. Uses real temp directories (and real symlinks where
/// the platform allows) because these guards exist precisely for filesystem
/// edge cases a mock can't reproduce.
/// </summary>
public sealed class FileValidationServiceTests : IDisposable
{
    private readonly string _root;

    public FileValidationServiceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "zooid-fv-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private PluginConfiguration ConfigWithRoots(params string[] roots)
    {
        var config = new PluginConfiguration();
        var server = new SourceServer { Url = "http://source:8096", Identity = new Jellyfin.Plugin.Zooid.Models.Configuration.ConnectionIdentity { Accepted = true } };
        foreach (var root in roots)
        {
            server.LibraryMappings.Add(new LibraryMapping
            {
                IsEnabled = true,
                SourceLibraryId = Guid.NewGuid().ToString(),
                LocalLibraryId = Guid.NewGuid().ToString(),
                LocalRootPath = root
            });
        }

        config.Servers.Add(server);
        return config;
    }

    /// <summary>
    /// The classic prefix trap: "/media/videos_evil" must not pass as inside
    /// "/media/videos".
    /// </summary>
    [Fact]
    public void IsPathWithinLibrary_SiblingWithSharedPrefix_Rejected()
    {
        var lib = Path.Combine(_root, "videos");
        Directory.CreateDirectory(lib);
        var config = ConfigWithRoots(lib);

        Assert.False(FileValidationService.IsPathWithinLibrary(lib + "_evil/movie.mkv", config));
        Assert.True(FileValidationService.IsPathWithinLibrary(Path.Combine(lib, "movie.mkv"), config));
    }

    /// <summary>
    /// A path under any of a split mapping's paths is inside the library.
    /// True: a title placed on a second path downloads, and can be removed later.
    /// False: every title placed on a split path fails as a path traversal.
    /// </summary>
    [Fact]
    public void IsPathWithinLibrary_SplitPath_Accepted()
    {
        var first = Path.Combine(_root, "first");
        var second = Path.Combine(_root, "second");
        var config = ConfigWithRoots(first);
        config.Servers[0].LibraryMappings[0].SplitRootPaths = new List<string> { second };

        Assert.True(FileValidationService.IsPathWithinLibrary(Path.Combine(second, "Show", "e1.mkv"), config));
        Assert.Equal(second, FileValidationService.GetContainingLibraryRoot(Path.Combine(second, "Show", "e1.mkv"), config));
    }

    /// <summary>
    /// Disabled mappings must not vouch for a path, a file under a disabled
    /// mapping's root is out of bounds for deletion.
    /// </summary>
    [Fact]
    public void IsPathWithinLibrary_DisabledMapping_DoesNotMatch()
    {
        var lib = Path.Combine(_root, "videos");
        var config = ConfigWithRoots(lib);
        config.Servers[0].LibraryMappings[0].IsEnabled = false;

        Assert.False(FileValidationService.IsPathWithinLibrary(Path.Combine(lib, "movie.mkv"), config));
    }

    /// <summary>
    /// Traversal sequences resolve before comparison. Escaping via ".." from
    /// inside a library must be caught.
    /// </summary>
    [Fact]
    public void IsPathWithinLibrary_DotDotEscape_Rejected()
    {
        var lib = Path.Combine(_root, "videos");
        var config = ConfigWithRoots(lib);

        Assert.False(FileValidationService.IsPathWithinLibrary(Path.Combine(lib, "..", "other", "movie.mkv"), config));
    }

    /// <summary>
    /// GetContainingLibraryRoot returns the actual matching root (the symlink
    /// walk needs the right boundary) and null for outsiders.
    /// </summary>
    [Fact]
    public void GetContainingLibraryRoot_ReturnsMatchingRootOrNull()
    {
        var libA = Path.Combine(_root, "a");
        var libB = Path.Combine(_root, "b");
        var config = ConfigWithRoots(libA, libB);

        Assert.Equal(libB, FileValidationService.GetContainingLibraryRoot(Path.Combine(libB, "x.mkv"), config));
        Assert.Null(FileValidationService.GetContainingLibraryRoot(Path.Combine(_root, "c", "x.mkv"), config));
        Assert.Null(FileValidationService.GetContainingLibraryRoot(null, config));
    }

    /// <summary>
    /// A plain nested directory is not flagged, the guard must not block
    /// ordinary deletions.
    /// </summary>
    [Fact]
    public void HasSymlinkedDirectoryComponent_PlainDirectories_False()
    {
        var lib = Path.Combine(_root, "videos");
        var nested = Path.Combine(lib, "show", "season1");
        Directory.CreateDirectory(nested);

        Assert.False(FileValidationService.HasSymlinkedDirectoryComponent(Path.Combine(nested, "e1.mkv"), lib));
    }

    /// <summary>
    /// A symlinked directory between the file and the root IS flagged: the
    /// physical file may live outside the library even though the lexical
    /// path is inside it. Skipped on platforms where the test can't create
    /// symlinks (e.g. Windows without developer mode).
    /// </summary>
    [Fact]
    public void HasSymlinkedDirectoryComponent_LinkedDirInsideRoot_True()
    {
        var lib = Path.Combine(_root, "videos");
        var outside = Path.Combine(_root, "outside-target");
        Directory.CreateDirectory(lib);
        Directory.CreateDirectory(outside);

        var link = Path.Combine(lib, "linked");
        try
        {
            Directory.CreateSymbolicLink(link, outside);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return; // platform can't create symlinks; nothing to verify here
        }

        Assert.True(FileValidationService.HasSymlinkedDirectoryComponent(Path.Combine(link, "movie.mkv"), lib));
    }

    /// <summary>
    /// The file itself being a symlink is fine, deleting a link leaves its
    /// target intact, only directory components are dangerous.
    /// </summary>
    [Fact]
    public void HasSymlinkedDirectoryComponent_FileIsLink_False()
    {
        var lib = Path.Combine(_root, "videos");
        Directory.CreateDirectory(lib);
        var target = Path.Combine(_root, "target.mkv");
        File.WriteAllText(target, "x");

        var link = Path.Combine(lib, "movie.mkv");
        try
        {
            File.CreateSymbolicLink(link, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return;
        }

        Assert.False(FileValidationService.HasSymlinkedDirectoryComponent(link, lib));
    }

    /// <summary>
    /// A path is placed in a root folder only when it is that folder or inside it, and the first root in order wins.
    /// True: a folder that only shares the root's first letters is never taken for part of the library.
    /// False: a delete in /media/movies2 would pass as a delete inside /media/movies.
    /// </summary>
    [Theory]
    [InlineData("/media/movies/Film/film.mkv", "/media/movies")]
    [InlineData("/media/movies", "/media/movies")]
    [InlineData("/media/movies/", "/media/movies")]
    [InlineData("/media/movies2/Film/film.mkv", null)]
    [InlineData("/media/movie", null)]
    [InlineData("/media", null)]
    [InlineData("/media/movies/kids/Film/film.mkv", "/media/movies")]
    public void GetContainingLibraryRoot_BoundsByWholeFolderNames(string path, string? expected)
    {
        var config = ConfigWithRoots("/media/movies", "/media/movies/kids");

        var root = FileValidationService.GetContainingLibraryRoot(path, config);

        Assert.Equal(expected, root);
    }

    /// <summary>
    /// An existing folder that can be written passes the probe and holds no probe file afterward.
    /// True: the settings page accepts a usable folder and leaves it clean.
    /// False: every probe would litter the library with a hidden file.
    /// </summary>
    [Fact]
    public void HasWritePermission_WritableFolder_IsTrueAndLeavesNothingBehind()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "library")).FullName;

        var writable = FileValidationService.HasWritePermission(Path.Combine(folder, "Film.mkv"));

        Assert.True(writable);
        Assert.Empty(Directory.EnumerateFileSystemEntries(folder));
    }

    /// <summary>
    /// A folder that does not exist is created and passes.
    /// True: a new download folder is made ready by the probe.
    /// False: a first run into a new folder would be refused.
    /// </summary>
    [Fact]
    public void HasWritePermission_MissingFolder_CreatesIt()
    {
        var folder = Path.Combine(_root, "new", "nested");

        var writable = FileValidationService.HasWritePermission(Path.Combine(folder, "Film.mkv"));

        Assert.True(writable);
        Assert.True(Directory.Exists(folder));
    }

    /// <summary>
    /// No path, an empty path, and a path that runs through a file all fail the probe.
    /// True: an unusable folder is reported before a download is tried.
    /// False: the probe would throw, or a download would start into a place it cannot write.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void HasWritePermission_UnusablePath_IsFalse(int scenario)
    {
        var path = scenario switch
        {
            0 => null,
            1 => string.Empty,
            _ => Path.Combine(WriteFile("a-file.txt"), "below", "Film.mkv")
        };

        var writable = FileValidationService.HasWritePermission(path);

        Assert.False(writable);
    }

    private string WriteFile(string name)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllText(path, "x");
        return path;
    }

    /// <summary>
    /// A download is skipped only when the local file exists with the source's size.
    /// True: a file already in place is never fetched again.
    /// False: every run downloads files it already has, or a short file is kept as complete.
    /// </summary>
    [Fact]
    public void ShouldSkipDownload_LocalFile_SkipsOnlyAMatchingSize()
    {
        var path = Path.Combine(_root, "film.mkv");
        File.WriteAllText(path, "12345");

        var matching = FileValidationService.ShouldSkipDownload(new SyncItem { LocalPath = path, SourceSize = 5 }, 0, out var reason);
        var shorter = FileValidationService.ShouldSkipDownload(new SyncItem { LocalPath = path, SourceSize = 9 }, 0, out var noReason);
        var missing = FileValidationService.ShouldSkipDownload(new SyncItem { LocalPath = Path.Combine(_root, "gone.mkv"), SourceSize = 5 }, 0, out _);

        Assert.True(matching);
        Assert.NotNull(reason);
        Assert.False(shorter);
        Assert.Null(noReason);
        Assert.False(missing);
        Assert.Throws<ArgumentNullException>(() => FileValidationService.ShouldSkipDownload(null!, 0, out _));
    }

    /// <summary>
    /// The one rule that says whether the file here is the row's meets plain copies, converted ones, and ones passed on.
    /// True: a converted copy counts only at its own size and only while its original is the one it was made from.
    /// False: a size that differs because of a conversion would read as a change, or a changed original would be missed.
    /// </summary>
    [Theory]
    [InlineData(0, 0, 100, 100, true)]
    [InlineData(0, 0, 10, 100, false)]
    [InlineData(10, 100, 10, 100, true)]
    [InlineData(10, 100, 9, 100, false)]
    [InlineData(10, 100, 10, 101, false)]
    [InlineData(10, 100, 100, 100, true)]
    [InlineData(10, 0, 10, 10, true)]
    [InlineData(10, 0, 10, 100, false)]
    [InlineData(10, 0, 10, 0, false)]
    public void IsRowsFile_ComparesLikeWithLike(long converted, long from, long here, long source, bool expected)
        => Assert.Equal(expected, FileValidationService.IsRowsFile(new SyncItem { ConvertedSize = converted, ConvertedFrom = from }, here, source, 0));
}
