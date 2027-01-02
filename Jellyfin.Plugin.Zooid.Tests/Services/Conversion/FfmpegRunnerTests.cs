using System;
using System.Linq;
using Jellyfin.Plugin.Zooid.Services.Conversion;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Conversion;

/// <summary>What is given to ffmpeg, and how its progress is read.</summary>
public sealed class FfmpegRunnerTests
{
    /// <summary>
    /// A file whose name holds quotes, spaces, and a leading dash is converted.
    /// True: each path is one argument of its own, with the input after -i and the output last.
    /// False: a file name could be read as options.
    /// </summary>
    [Fact]
    public void CommandLine_KeepsPathsWhole()
    {
        var line = FfmpegRunner.CommandLine("/media/-y \"a\" b.mkv", "/tmp/out.mp4", ["-hwaccel", "cuda"], ["-c", "copy"]).ToList();

        Assert.EndsWith("/media/-y \"a\" b.mkv", line[line.IndexOf("-i") + 1], StringComparison.Ordinal);
        Assert.EndsWith("/tmp/out.mp4", line[^1], StringComparison.Ordinal);
        Assert.True(line.IndexOf("-hwaccel") < line.IndexOf("-i"));
        Assert.True(line.IndexOf("-c") > line.IndexOf("-i"));
    }

    /// <summary>
    /// ffmpeg writes a line.
    /// True: the time it has reached is read, and every other line is passed over.
    /// False: progress would jump or the conversion would stop on an odd line.
    /// </summary>
    [Theory]
    [InlineData("out_time_us=1500000", 1.5)]
    [InlineData("out_time_us=N/A", null)]
    [InlineData("frame=12", null)]
    [InlineData(null, null)]
    public void ProgressOf_ReadsTheTime(string? line, double? seconds)
        => Assert.Equal(seconds, FfmpegRunner.ProgressOf(line)?.TotalSeconds);
}
