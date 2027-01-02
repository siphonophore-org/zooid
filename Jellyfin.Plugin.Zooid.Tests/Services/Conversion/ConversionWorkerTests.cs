using System;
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

/// <summary>
/// The source's queue of conversions, with a stand-in for ffmpeg that writes a small file.
/// </summary>
public sealed class ConversionWorkerTests : IDisposable
{
    private static readonly ConversionWish Wish = TestProfiles.Compatible;

    private readonly SyncTempFolder _folder = new("convert-worker");
    private readonly FakeConfigManager _config;
    private readonly ManualTimeProvider _time = new();
    private readonly FakeConversionRunner _runner = new();
    private readonly ConversionWorker _worker;

    public ConversionWorkerTests()
    {
        _config = new FakeConfigManager(_folder.Folder("tmp"));
        _config.Configuration.EnableContentSync = true;
        _config.Configuration.ConvertDownloads = true;
        _config.Configuration.MinimumFreeDiskSpaceGb = 0;
        _worker = new ConversionWorker(_config, _runner, NullLogger<ConversionWorker>.Instance, _time);
    }

    public void Dispose()
    {
        _worker.Dispose();
        _folder.Dispose();
    }

    private ConversionSource File_(string name = "Film.mkv") => new(Guid.NewGuid(), _folder.Write(name, "source"), false, [], 6, TimeSpan.FromMinutes(90));

    private string[] Kept() => Directory.Exists(_folder.PathOf("tmp", "converted")) ? Directory.GetFiles(_folder.PathOf("tmp", "converted")) : [];

    private async Task Run()
    {
        _worker.Advance(CancellationToken.None);
        await _worker.Running;
    }

    /// <summary>
    /// A server asks for a file, asks again until it is ready, reads it, and lets it go.
    /// True: the file is made once, only the server that asked finds it, and it is deleted after.
    /// False: a file would be made at each question, be open to others, or fill the disk.
    /// </summary>
    [Fact]
    public async Task Ask_UntilReady_ThenReleased()
    {
        var film = File_();
        Assert.Equal(ConversionState.Queued, _worker.Ask("b", film, Wish).State);

        await Run();
        var ready = _worker.Ask("b", film, Wish);

        Assert.Equal(ConversionState.Ready, ready.State);
        Assert.Equal(4, ready.Size);
        Assert.Equal(6, ready.SourceSize);
        Assert.Equal(".mp4", ready.Extension);
        Assert.Equal("made", File.ReadAllText(_worker.Find("b", film.ItemId, ready.Id!)!.Path));
        Assert.Null(_worker.Find("c", film.ItemId, ready.Id!));
        Assert.Null(_worker.Find("b", Guid.NewGuid(), ready.Id!));
        Assert.Single(_runner.Converted);

        _worker.Release("b", film.ItemId, ready.Id!);
        Assert.Empty(Kept());
    }

    /// <summary>
    /// A server fills its places, then goes on asking about one file that has none.
    /// True: the file waits while the others were asked about lately, and then takes a place and is converted.
    /// False: a large first sync would stand still until the places run out on their own.
    /// </summary>
    [Fact]
    public async Task PlacesFull_FileStillAskedAbout_TakesOneNobodyAsksAbout()
    {
        for (var i = 0; i < ConversionWorker.MostPerPeer; i++)
        {
            _worker.Ask("b", File_($"Film {i}.mkv"), Wish);
        }

        var wanted = File_("Wanted.mkv");
        _worker.Ask("b", wanted, Wish);
        _time.Advance(TimeSpan.FromMinutes(1));
        _worker.Ask("b", wanted, Wish);
        _time.Advance(TimeSpan.FromMinutes(1.5));
        _worker.Ask("b", wanted, Wish);
        await Run();

        Assert.Equal(ConversionState.Ready, _worker.Ask("b", wanted, Wish).State);
        Assert.Single(_runner.Converted);
    }

    /// <summary>
    /// Two servers ask for one file in one format.
    /// True: it is made once, and kept until both are done with it.
    /// False: the first server to finish would delete the file under the second.
    /// </summary>
    [Fact]
    public async Task TwoServers_ShareOneFile()
    {
        var film = File_();
        _worker.Ask("b", film, Wish);
        _worker.Ask("c", film, Wish);
        await Run();
        var id = _worker.Ask("b", film, Wish).Id!;

        _worker.Release("b", film.ItemId, id);
        Assert.NotNull(_worker.Find("c", film.ItemId, id));
        _worker.Release("c", film.ItemId, id);

        Assert.Single(_runner.Converted);
        Assert.Empty(Kept());
    }

    /// <summary>
    /// The setting is off, or the file already fits.
    /// True: the answer is to take the original.
    /// False: a server would wait for a file that is never made.
    /// </summary>
    [Fact]
    public async Task OffOrFits_AnswersOriginal()
    {
        var film = File_("Fits.mp4");
        _runner.Codec = "h264";
        _worker.Ask("b", film, Wish);
        await Run();
        Assert.Equal(ConversionState.Original, _worker.Ask("b", film, Wish).State);

        _config.Configuration.ConvertDownloads = false;
        Assert.Equal(ConversionState.Original, _worker.Ask("b", File_(), Wish).State);
    }

    /// <summary>
    /// ffmpeg refuses the file, makes a short one, or the source changes while it runs.
    /// True: the conversion fails with a reason and leaves nothing, and is tried again after a while.
    /// False: a broken or outdated film would be sent out as a good one.
    /// </summary>
    [Theory]
    [InlineData("refused")]
    [InlineData("short")]
    [InlineData("changed")]
    public async Task Failure_TellsTheReasonAndIsTriedAgain(string how)
    {
        var film = File_();
        switch (how)
        {
            case "refused": _runner.Outcomes.Enqueue(new IOException("no")); break;
            case "short": _runner.MadeLength = TimeSpan.FromMinutes(20); break;
            default: _runner.During = () => File.AppendAllText(film.Path, "more"); break;
        }

        var asked = _worker.Ask("b", film, Wish);
        await Run();

        Assert.Null(_worker.Find("b", film.ItemId, asked.Id!));
        Assert.Empty(Kept());
        if (how == "changed")
        {
            // The new file is another conversion.
            Assert.NotEqual(asked.Id, _worker.Ask("b", film, Wish).Id);
            return;
        }

        Assert.Equal(ConversionState.Failed, _worker.Ask("b", film, Wish).State);
        Assert.NotEmpty(_worker.Ask("b", film, Wish).Reason!);

        _time.Advance(TimeSpan.FromMinutes(11));
        _runner.MadeLength = TimeSpan.FromMinutes(90);
        _worker.Advance(CancellationToken.None);
        _worker.Ask("b", film, Wish);
        await Run();
        Assert.Equal(ConversionState.Ready, _worker.Ask("b", film, Wish).State);
    }

    /// <summary>
    /// Files wait their turn, and the server that asked for one stops asking.
    /// True: one runs at a time in the order asked for, and a file nobody asks about any more is not made.
    /// False: a source would run many encodes at once, or work for hours for a server that has gone.
    /// </summary>
    [Fact]
    public async Task Queue_RunsInOrderAndSkipsTheForgotten()
    {
        var (one, two, three) = (File_("1.mkv"), File_("2.mkv"), File_("3.mkv"));
        _worker.Ask("b", one, Wish);
        _time.Advance(TimeSpan.FromSeconds(1));
        _worker.Ask("b", two, Wish);
        _time.Advance(TimeSpan.FromSeconds(1));
        _worker.Ask("b", three, Wish);

        await Run();
        _time.Advance(TimeSpan.FromMinutes(5));
        _worker.Ask("b", three, Wish);
        await Run();
        await Run();

        Assert.Equal(["1.mkv", "3.mkv"], _runner.Converted);
    }

    /// <summary>
    /// The server that asked goes quiet while its file is being made, or the setting is turned off.
    /// True: the encode stops and its half file is deleted.
    /// False: the source would keep working for nobody.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Running_StopsWhenNobodyWaits(bool turnedOff)
    {
        _runner.Hold = new TaskCompletionSource();
        _worker.Ask("b", File_(), Wish);
        _worker.Advance(CancellationToken.None);
        Assert.False(_worker.Running.IsCompleted);

        _config.Configuration.ConvertDownloads = !turnedOff;
        _time.Advance(turnedOff ? TimeSpan.FromSeconds(5) : TimeSpan.FromMinutes(16));
        _worker.Advance(CancellationToken.None);
        await _worker.Running;

        Assert.Empty(Kept());
    }

    /// <summary>
    /// Finished files reach the room set for them.
    /// True: no other file is made until one is taken.
    /// False: converted files would fill the source's disk.
    /// </summary>
    [Fact]
    public async Task StorageLimit_HoldsTheNextFile()
    {
        _config.Configuration.ConvertedStorageGb = 0;
        var film = File_();
        _worker.Ask("b", film, Wish);
        await Run();
        Assert.Empty(_runner.Converted);

        _config.Configuration.ConvertedStorageGb = 1;
        await Run();
        Assert.Single(_runner.Converted);
    }

    /// <summary>
    /// Files from before a restart are in the folder, with one that is not this plugin's.
    /// True: only the plugin's own are deleted.
    /// False: old conversions would pile up, or someone's file would be lost.
    /// </summary>
    [Fact]
    public void FirstTick_CleansOnlyItsOwnFiles()
    {
        _folder.Write(Path.Combine("tmp", "converted", new string('a', 32) + ".mp4"));
        _folder.Write(Path.Combine("tmp", "converted", "holiday.mp4"));

        _worker.Advance(CancellationToken.None);

        Assert.Equal("holiday.mp4", Path.GetFileName(Assert.Single(Kept())));
    }

    /// <summary>
    /// A converted file's length is compared with its source's.
    /// True: a second or a hundredth either way passes, and an unknown source length passes.
    /// False: good files would be refused, or cut ones sent.
    /// </summary>
    [Theory]
    [InlineData(60, 61, true)]
    [InlineData(60, 50, false)]
    [InlineData(7200, 7140, true)]
    [InlineData(0, 5, true)]
    [InlineData(60, 0, false)]
    public void SameLength_AllowsASmallDifference(int wanted, int made, bool same)
        => Assert.Equal(same, ConversionWorker.SameLength(TimeSpan.FromSeconds(wanted), TimeSpan.FromSeconds(made)));

    /// <summary>
    /// The hardware encoder fails on a file, or stops early without an error.
    /// True: the file is converted in software, and the server that asked never sees the failure.
    /// False: a file the hardware cannot make would stay unconverted.
    /// </summary>
    /// <param name="stopsEarly">Whether it writes a short file instead of failing.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HardwareFails_SoftwareConverts(bool stopsEarly)
    {
        _runner.Hardware = new HardwareVideo(HardwareAccelerationType.nvenc, string.Empty, false, ["h264_nvenc"], ["vc1"], true, true);
        if (stopsEarly)
        {
            _runner.MadeLength = TimeSpan.FromMinutes(10);
            _runner.During = () => _runner.MadeLength = TimeSpan.FromMinutes(_runner.Converted.Count == 1 ? 10 : 90);
        }
        else
        {
            _runner.Outcomes.Enqueue(new IOException("no device"));
        }

        var film = File_();
        _worker.Ask("b", film, Wish);
        await Run();

        Assert.Equal(ConversionState.Ready, _worker.Ask("b", film, Wish).State);
        Assert.Equal(new[] { true, false }, _runner.Before.Select(b => b.Contains("-hwaccel")));
    }
}
