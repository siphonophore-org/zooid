using System;
using Jellyfin.Plugin.Zooid.Models.Depots;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Models.Depots;

/// <summary>
/// A Pool table row names its title by its folder on the source, and sums its held files.
/// </summary>
public class PoolTitleRowTests
{
    /// <summary>
    /// The row takes the last folder of the title key's path, whichever separator the source uses, and sums the files.
    /// True: the Pool table shows Bluey, not the source's whole path, for Windows and Linux sources alike.
    /// False: a row would show a server ID and a long path, or one row per episode.
    /// </summary>
    [Theory]
    [InlineData("SRC|/media/shows/Bluey", "Bluey")]
    [InlineData("SRC|D:\\Shows\\Bluey\\", "Bluey")]
    [InlineData("SRC|Loose.mkv", "Loose.mkv")]
    public void Of_NamesTheTitleAndSumsItsFiles(string titleId, string name)
    {
        var read = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);

        var row = PoolTitleRow.Of(titleId, new[]
        {
            new PoolEntry { Size = 10, Score = 0.3, Reason = PoolReason.Watching, LastReadUtc = read },
            new PoolEntry { Size = 5, Score = 0.3, Reason = PoolReason.Watching }
        }, null);

        Assert.Equal((name, string.Empty, PoolReason.Watching, 15L, (DateTime?)read), (row.Name, row.Source, row.Reason, row.Bytes, row.LastReadUtc));
    }
}
