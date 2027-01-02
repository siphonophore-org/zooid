using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.Conversion;
using Jellyfin.Plugin.Zooid.Services.Conversion;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Conversion;

/// <summary>The source's converted streams, with a stand-in for ffmpeg that writes small segments.</summary>
public sealed class ConvertedStreamsTests : IDisposable
{
    private static readonly ConversionWish Wish = TestProfiles.Compatible;

    private readonly SyncTempFolder _folder = new("convert-streams");
    private readonly FakeConfigManager _config;
    private readonly ManualTimeProvider _time = new();
    private readonly FakeConversionRunner _runner = new();
    private readonly ConvertedStreams _streams;

    /// <summary>Initializes a new instance of the <see cref="ConvertedStreamsTests"/> class.</summary>
    public ConvertedStreamsTests()
    {
        _config = new FakeConfigManager(_folder.Folder("tmp"));
        _config.Configuration.ConvertDownloads = true;
        _config.Configuration.MinimumFreeDiskSpaceGb = 0;
        _runner.Run = (arguments, token) => MakeAsync(arguments, 5, token);
        _streams = new ConvertedStreams(_config, _runner, NullLogger<ConvertedStreams>.Instance, _time);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _streams.Dispose();
        _folder.Dispose();
    }

    private ConversionSource Film(string name = "Film.mkv", string codec = "hevc") => new(
        Guid.NewGuid(), _folder.Write(name, "source"), false,
        [new MediaStream { Type = MediaStreamType.Video, Index = 0, Codec = codec, Width = 1920, Height = 1080 }, new MediaStream { Type = MediaStreamType.Audio, Index = 1, Codec = "aac", Channels = 2 }],
        6, TimeSpan.FromMinutes(90));

    /// <summary>Writes a few segments of each track from the first one asked for, then runs until it is stopped.</summary>
    private static async Task MakeAsync(IReadOnlyList<string> arguments, int count, CancellationToken token)
    {
        var first = FirstOf(arguments);
        foreach (var pattern in arguments.Where(a => a.EndsWith("%d.m4s", StringComparison.Ordinal)))
        {
            Write(Path.Combine(Path.GetDirectoryName(pattern)!, "init.mp4"), "header");
            for (var i = first; i < first + count; i++)
            {
                Write(pattern.Replace("%d", i.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal), "segment " + i);
            }
        }

        await Task.Delay(Timeout.Infinite, token);
    }

    /// <summary>Writes a file that exists only once it is whole, as ffmpeg does.</summary>
    private static void Write(string path, string text)
    {
        File.WriteAllText(path + ".tmp", text);
        File.Move(path + ".tmp", path, overwrite: true);
    }

    private static int FirstOf(IReadOnlyList<string> arguments) => int.Parse(arguments[arguments.ToList().IndexOf("-start_number") + 1], CultureInfo.InvariantCulture);

    private async Task<string?> Read(ConversionSource film, string id, int track, int segment, string peer = "b", string viewer = "v")
    {
        var file = await _streams.OpenSegmentAsync(peer, viewer, film.ItemId, id, track, segment, CancellationToken.None);
        if (file is null)
        {
            return null;
        }

        using var reader = new StreamReader(file);
        return await reader.ReadToEndAsync();
    }

    /// <summary>
    /// A stream starts at the beginning, and another far into the film.
    /// True: both name keyframe times counted from the first picture read, which is how ffmpeg counts them.
    /// False: after a jump no segment would end on time, and the stream would run out early.
    /// </summary>
    /// <param name="first">The first segment made.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1200)]
    public void CommandLine_CountsKeyframesFromTheFirstPicture(int first)
    {
        var line = ConvertedStreams.CommandLine("/media/Film.mkv", "/tmp/run", ConversionPlanner.PlanStream(Film(), Wish)!, first).ToList();

        Assert.Equal("expr:gte(t,n_forced*3)", line[line.IndexOf("-force_key_frames") + 1]);
        Assert.Equal(first > 0, line.Contains("-ss"));
    }

    /// <summary>
    /// A viewer reads the start as every reader does, jumps an hour in, and plays on.
    /// True: ffmpeg starts again at the jump and nowhere else, and the kept start is read with no third run.
    /// False: a jump would wait for the whole film, or each read of the start would throw the viewer back.
    /// </summary>
    [Fact]
    public async Task Jump_StartsThere_AndKeepsTheStart()
    {
        var film = Film();
        var id = _streams.Open("b", "v", film, Wish).StreamId!;

        Assert.Equal("header", await Read(film, id, 0, ConvertedStreams.Header));
        Assert.Equal("segment 0", await Read(film, id, 0, 0));
        Assert.Equal("segment 0", await Read(film, id, 1, 0));
        Assert.Equal("segment 1200", await Read(film, id, 0, 1200));
        Assert.Equal("segment 1200", await Read(film, id, 1, 1200));
        Assert.Equal("segment 1201", await Read(film, id, 0, 1201));
        Assert.Equal("header", await Read(film, id, 0, ConvertedStreams.Header));
        Assert.Equal("segment 0", await Read(film, id, 0, 0));

        Assert.Equal(new[] { 0, 1200 }, _runner.Runs.Select(FirstOf));
    }

    /// <summary>
    /// Another server, another viewer, another item, and a segment or track that does not exist are asked for.
    /// True: none gets a file, and nothing is converted.
    /// False: a stream would be open to someone its checks never passed.
    /// </summary>
    [Fact]
    public async Task OpenSegment_NotTheirs_GivesNothing()
    {
        var film = Film();
        var id = _streams.Open("b", "v", film, Wish).StreamId!;

        Assert.Null(await Read(film, id, 0, 0, peer: "c"));
        Assert.Null(await Read(film, id, 0, 0, viewer: "w"));
        Assert.Null(await Read(film with { ItemId = Guid.NewGuid() }, id, 0, 0));
        Assert.Null(await Read(film, id, 2, 0));
        Assert.Null(await Read(film, id, 0, 1800));
        Assert.Null(await Read(film, id, 0, -2));
        Assert.Null(await Read(film, "nothing", 0, 0));
        Assert.Empty(_runner.Runs);
    }

    /// <summary>
    /// A file that fits, a server that does not convert, one that converts downloads only, and one with no place left are asked.
    /// True: each answers that the original plays.
    /// False: playback would be refused or the source overloaded.
    /// </summary>
    [Fact]
    public void Open_NotConverted_PlaysTheOriginal()
    {
        Assert.Null(_streams.Open("b", "v", Film(codec: "h264"), Wish).StreamId);

        _config.Configuration.ConvertMaxStreams = 1;
        Assert.NotNull(_streams.Open("b", "v", Film(), Wish).StreamId);
        Assert.NotNull(_streams.Open("b", "v", Film("Next.mkv"), Wish).StreamId);
        Assert.Null(_streams.Open("b", "w", Film(), Wish).StreamId);

        _config.Configuration.ConvertMaxStreams = 0;
        Assert.Null(_streams.Open("b", "x", Film(), Wish).StreamId);
        _config.Configuration.ConvertMaxStreams = 9;
        _config.Configuration.ConvertDownloads = false;
        Assert.Null(_streams.Open("b", "x", Film(), Wish).StreamId);
    }

    /// <summary>
    /// A viewer pauses for a while, comes back, and later leaves for good.
    /// True: ffmpeg stops after a minute, starts again where the viewer is, and every file is gone in the end.
    /// False: ffmpeg would run on for nobody, or the disk would fill.
    /// </summary>
    [Fact]
    public async Task NobodyWatching_StopsThenCleansUp()
    {
        var film = Film();
        var id = _streams.Open("b", "v", film, Wish).StreamId!;
        await _streams.SweepAsync();
        await Read(film, id, 0, 0);

        _time.Advance(TimeSpan.FromSeconds(61));
        await _streams.SweepAsync();
        Assert.Equal("segment 3", await Read(film, id, 0, 3));
        Assert.Equal(new[] { 0, 3 }, _runner.Runs.Select(FirstOf));

        _time.Advance(TimeSpan.FromMinutes(31));
        await _streams.SweepAsync();

        Assert.Null(await Read(film, id, 0, 0));
        Assert.Empty(Directory.GetFileSystemEntries(_folder.PathOf("tmp", ConvertedStreams.FolderName)));
    }

    /// <summary>
    /// ffmpeg fails on a file.
    /// True: the segment is not found, and the next play gets the original.
    /// False: the film could not be played at all.
    /// </summary>
    [Fact]
    public async Task FfmpegFails_NextPlayIsTheOriginal()
    {
        _runner.Run = (_, _) => throw new IOException("broken");
        var film = Film();
        var id = _streams.Open("b", "v", film, Wish).StreamId!;

        Assert.Null(await Read(film, id, 0, 0));
        Assert.Null(await Read(film, id, 0, 5));

        Assert.Single(_runner.Runs);
        Assert.Null(_streams.Open("b", "v", film, Wish).StreamId);
    }

    /// <summary>
    /// The film ends before the run time says.
    /// True: the segments past the end are not found, and ffmpeg is not started again for them.
    /// False: the end of every film would start ffmpeg over and over.
    /// </summary>
    [Fact]
    public async Task PastTheEnd_IsNotFound()
    {
        _runner.Run = (arguments, _) =>
        {
            foreach (var pattern in arguments.Where(a => a.EndsWith("%d.m4s", StringComparison.Ordinal)))
            {
                Write(pattern.Replace("%d", "0", StringComparison.Ordinal), "only");
            }

            return Task.CompletedTask;
        };
        var film = Film();
        var id = _streams.Open("b", "v", film, Wish).StreamId!;

        Assert.Equal("only", await Read(film, id, 0, 0));
        Assert.Null(await Read(film, id, 0, 1));
        Assert.Null(await Read(film, id, 0, 2));
        Assert.Single(_runner.Runs);
    }

    /// <summary>
    /// The hardware encoder refuses a film before anyone has seen it.
    /// True: the same request gets its segment from the software encoder.
    /// False: a codec the hardware lacks would never stream converted.
    /// </summary>
    [Fact]
    public async Task HardwareFailsAtTheStart_SoftwareTakesOver()
    {
        var film = OnHardware((arguments, token) => arguments.Contains("h264_nvenc") ? Task.FromException(new IOException("no such encoder")) : MakeAsync(arguments, 5, token));
        var id = _streams.Open("b", "v", film, Wish).StreamId!;

        Assert.Equal("header", await Read(film, id, 0, ConvertedStreams.Header));
        Assert.Equal("segment 0", await Read(film, id, 0, 0));
        Assert.Equal("segment 1200", await Read(film, id, 0, 1200));
        Assert.Equal(new[] { true, false, false }, _runner.Runs.Select(r => r.Contains("h264_nvenc")));
    }

    /// <summary>
    /// The hardware encoder fails after a viewer has part of the picture.
    /// True: the stream ends, and the next play is the original.
    /// False: the player would get pictures its header does not describe.
    /// </summary>
    [Fact]
    public async Task HardwareFailsLater_TheStreamEnds()
    {
        var film = OnHardware((arguments, token) => FirstOf(arguments) == 0 ? MakeAsync(arguments, 5, token) : Task.FromException(new IOException("the device went away")));
        var id = _streams.Open("b", "v", film, Wish).StreamId!;

        Assert.Equal("header", await Read(film, id, 0, ConvertedStreams.Header));
        Assert.Null(await Read(film, id, 0, 1200));
        Assert.Null(_streams.Open("b", "v", film, Wish).StreamId);
        Assert.All(_runner.Runs, r => Assert.Contains("h264_nvenc", r));
    }

    /// <summary>Gives this server an Nvidia encoder that does what a test says, and a film to stream.</summary>
    private ConversionSource OnHardware(Func<IReadOnlyList<string>, CancellationToken, Task> run)
    {
        _runner.Hardware = new HardwareVideo(HardwareAccelerationType.nvenc, string.Empty, false, ["h264_nvenc"], ["hevc"], true, true);
        _runner.Run = run;
        return Film();
    }
}
