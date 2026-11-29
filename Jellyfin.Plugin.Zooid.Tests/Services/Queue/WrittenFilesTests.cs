using System;
using Jellyfin.Plugin.Zooid.Services.Queue;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Queue;

/// <summary>
/// A file a sync wrote is remembered under either path separator, and nothing else is.
/// </summary>
public sealed class WrittenFilesTests
{
    /// <summary>
    /// A path with no value is never remembered.
    /// True: an item without a path is not mistaken for a file a sync wrote.
    /// False: every pathless item is silenced, or the mark throws inside a download.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Mark_NoPath_RemembersNothing(string? path)
    {
        WrittenFiles.Mark(path);

        Assert.False(WrittenFiles.WasWritten(path));
    }

    /// <summary>
    /// A file marked with one separator is found with the other.
    /// True: a file written on Windows is recognised when Jellyfin reports it with forward slashes.
    /// False: the download is announced to every peer as a new file.
    /// </summary>
    [Fact]
    public void WasWritten_OtherSeparator_FindsTheFile()
    {
        var name = Guid.NewGuid().ToString("N");
        WrittenFiles.Mark("D:\\Media\\Movies\\" + name + ".mkv");

        var found = WrittenFiles.WasWritten("D:/Media/Movies/" + name + ".mkv");

        Assert.True(found);
    }

    /// <summary>
    /// A file that was never marked is not remembered.
    /// True: a file an administrator adds by hand is announced.
    /// False: new files are silently kept from the pool.
    /// </summary>
    [Fact]
    public void WasWritten_NeverMarked_IsFalse()
    {
        var path = "/local/movies/" + Guid.NewGuid().ToString("N") + ".mkv";

        var found = WrittenFiles.WasWritten(path);

        Assert.False(found);
    }

    /// <summary>
    /// A file a sync removed counts as written and as removed, and a file it only wrote counts as written alone.
    /// True: the change observer stays quiet about both, and only a sync's own removals are kept from the hand deletions.
    /// False: a file deleted by hand soon after its download is taken for a sync's removal and comes back.
    /// </summary>
    [Fact]
    public void MarkRemoved_IsWrittenAndRemoved_MarkIsWrittenOnly()
    {
        var removed = "/local/movies/" + Guid.NewGuid().ToString("N") + ".mkv";
        var written = "/local/movies/" + Guid.NewGuid().ToString("N") + ".mkv";

        WrittenFiles.MarkRemoved(removed);
        WrittenFiles.Mark(written);

        Assert.Equal((true, true), (WrittenFiles.WasWritten(removed), WrittenFiles.WasRemoved(removed)));
        Assert.Equal((true, false), (WrittenFiles.WasWritten(written), WrittenFiles.WasRemoved(written)));
    }

    /// <summary>
    /// A file this server wrote while syncing is remembered in any case, so the library pickup does not announce it.
    /// True: a downloaded file is not sent back to every peer as a new file.
    /// False: each download echoes to the origin and the rest of the pool.
    /// </summary>
    [Fact]
    public void WasWritten_MarkedFile_IsFoundInAnyCase()
    {
        var path = "/local/Movies/" + Guid.NewGuid().ToString("N") + ".mkv";
        Assert.False(WrittenFiles.WasWritten(path));

        WrittenFiles.Mark(path);

        Assert.True(WrittenFiles.WasWritten(path));
        Assert.True(WrittenFiles.WasWritten(path.ToUpperInvariant()));
    }
}
