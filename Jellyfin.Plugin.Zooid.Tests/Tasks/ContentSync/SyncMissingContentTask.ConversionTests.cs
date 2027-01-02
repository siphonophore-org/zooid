using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.Common;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.ContentSync;
using Jellyfin.Plugin.Zooid.Models.Conversion;
using Jellyfin.Plugin.Zooid.Models.Peer;
using Jellyfin.Plugin.Zooid.Models.Sources;
using Jellyfin.Plugin.Zooid.Services.Clients;
using Jellyfin.Plugin.Zooid.Services.ContentSync.Downloads;
using Jellyfin.Plugin.Zooid.Services.ContentSync.Tables;
using Jellyfin.Plugin.Zooid.Services.Conversion;
using Jellyfin.Plugin.Zooid.Services.Database;
using Jellyfin.Plugin.Zooid.Services.Files;
using Jellyfin.Plugin.Zooid.Tasks.Common;
using Jellyfin.Plugin.Zooid.Tasks.ContentSync;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Jellyfin.Plugin.Zooid.Utilities;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Tasks.ContentSync;

/// <summary>
/// The download of a converted copy, against a source that answers over HTTP: waiting, arriving, replacing what was here, and giving up.
/// </summary>
[Collection(DownloadsCollection.Name)]
public sealed class SyncMissingContentTaskConversionTests : IDisposable
{
    private const string Item = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string Job = "0123456789abcdef0123456789abcdef";
    private const string Asked = "/Zooid/Peer/Items/" + Item + "/Converted";
    private const string OriginalBytes = "the original file";
    private const string ConvertedBytes = "converted";
    private const string CopyBytes = "converted elsewhere";
    private const string Copied = "cccccccccccccccccccccccccccccccc";

    private readonly SyncTempFolder _folder = new("convert-download");
    private readonly SyncDatabase _database;
    private readonly ContentSyncTableManager _table;
    private readonly FakeConfigManager _config;
    private readonly SourceServer _server;
    private readonly TaskSourceHandler _source = new();
    private readonly SyncMissingContentTask _task;
    private readonly TaskClientFactory _others = new();
    private readonly ConversionAsks _asks = new();
    private ConversionAnswer _answer = new() { State = ConversionState.Ready, Id = Job, Size = ConvertedBytes.Length, SourceSize = OriginalBytes.Length, Extension = ".mp4" };
    private string _pieces = ConvertedBytes;

    public SyncMissingContentTaskConversionTests()
    {
        _database = new SyncDatabase(NullLogger<SyncDatabase>.Instance, _folder.Root);
        _table = new ContentSyncTableManager(new FixedProvider(_database), NullLogger<ContentSyncTableManager>.Instance);
        _config = new FakeConfigManager(_folder.PathOf("tmp"));
        _config.Configuration.MinimumFreeDiskSpaceGb = 0;
        _config.Configuration.MaxRetryCount = 1;
        _config.Configuration.AsCompatible();
        _server = new SourceServer
        {
            Key = "a",
            Url = "http://convert-" + Guid.NewGuid().ToString("N") + ":8096",
            Identity = new ConnectionIdentity { Accepted = true, ServerId = new string('1', 32) },
            Mode = ServerMode.Pull,
            LibraryMappings = { new LibraryMapping { SourceLibraryId = "lib", LocalLibraryId = "here", SourceRootPath = "/src", LocalRootPath = _folder.Folder("library") } }
        };
        _config.Configuration.Servers.Add(_server);
        Offers(true);
        _source.On(Asked, _ => TaskSourceHandler.Json(JsonSerializer.Serialize(_answer)));
        _source.On(Asked + "/" + Job, _ => new HttpResponseMessage(HttpStatusCode.NoContent));
        _source.On(Asked + "/" + Job + "/File", _ => Bytes(ConvertedBytes));
        _source.On(Asked + "/" + Job + "/Pieces", _ => Pieces(_pieces));
        _source.On("/Zooid/Peer/Items/" + Item + "/File", _ => Bytes(OriginalBytes));
        _source.On("/Zooid/Peer/Items/" + Item + "/Pieces", _ => Pieces(OriginalBytes));
        _source.OnJson("/Zooid/Peer/Copies", "{\"Copies\":[]}");
        var (library, _) = InterfaceStub.Create<ILibraryManager>();
        var (monitor, _) = InterfaceStub.Create<ILibraryMonitor>();
        _task = new SyncMissingContentTask(NullLogger<SyncMissingContentTask>.Instance, library, monitor, _config, _table, _others, new DownloadService(NullLogger<DownloadService>.Instance), asks: _asks);
    }

    public void Dispose()
    {
        _database.Dispose();
        _folder.Dispose();
    }

    private static HttpResponseMessage Bytes(string text) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(text)) };

    private static HttpResponseMessage Pieces(string text)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(text));
        var list = PieceList.HashAsync(stream, CancellationToken.None).GetAwaiter().GetResult();
        var answer = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(list.ToBytes()) };
        answer.Headers.Add("X-Zooid-File-Id", list.FileId);
        return answer;
    }

    private void Offers(bool converts)
        => _source.OnJson("/Zooid/Peer/Capabilities", "{\"ServerId\":\"" + new string('1', 32) + "\",\"Features\":[" + (converts ? "\"" + ConversionFeature.Name + "\"" : string.Empty) + "]}");

    private string WantedFormat => ConversionProfiles.FormatText(ConversionProfiles.WishOf(_config.Configuration), false)!;

    /// <summary>Adds another server this one copies from, and says what it holds of the film.</summary>
    private TaskSourceHandler Other(string key, PeerCopy? copy, bool converts = false, PeerLoad? load = null)
    {
        _config.Configuration.Servers.Add(new SourceServer
        {
            Key = key,
            Url = "http://convert-" + key + "-" + Guid.NewGuid().ToString("N") + ":8096",
            Identity = new ConnectionIdentity { Accepted = true, ServerId = new string(key[0], 32) },
            Mode = ServerMode.Pull,
            LibraryMappings = { new LibraryMapping { SourceLibraryId = "lib" + key, LocalLibraryId = "here", SourceRootPath = "/" + key, LocalRootPath = _folder.PathOf("library") } }
        });
        return _others.HandlerFor(key)
            .OnJson("/Zooid/Peer/Copies", JsonSerializer.Serialize(new PeerCopiesResponse { Copies = copy is null ? [] : [copy], Load = load }))
            .OnJson("/Zooid/Peer/Capabilities", "{\"Features\":[" + (converts ? "\"Convert\"" : string.Empty) + "]}")
            .On("/Zooid/Peer/Items/" + Copied + "/File", _ => Bytes(CopyBytes))
            .On("/Zooid/Peer/Items/" + Copied + "/Pieces", _ => Pieces(CopyBytes));
    }

    /// <summary>A converted copy of the film as another server lists it.</summary>
    private PeerCopy Held(string key, string? format = null, long? madeFrom = null, string? origin = null) => new()
    {
        Path = "/" + key + "/Film/Film.mp4",
        OriginalPath = "/" + key + "/Film/Film.mkv",
        OriginServerId = origin ?? new string('1', 32),
        Converted = true,
        ItemId = Copied,
        Size = CopyBytes.Length,
        Conversion = new ConversionRecord(madeFrom ?? OriginalBytes.Length, format ?? WantedFormat)
    };

    private string Here(string name) => _folder.PathOf("library", "Film", name);

    private SyncItem Queue(Action<SyncItem>? change = null)
    {
        var row = new SyncItem
        {
            SourceLibraryId = "lib",
            LocalLibraryId = "here",
            SourceItemId = Item,
            SourcePath = "/src/Film/Film.mkv",
            SourceSize = OriginalBytes.Length,
            SourceCreateDate = DateTime.UtcNow,
            LocalPath = Here("Film.mkv"),
            Status = SyncStatus.Queued,
            StatusDate = DateTime.UtcNow,
            ServerKey = "a"
        };
        change?.Invoke(row);
        _table.Upsert(row);
        return _table.GetByKey(Item)!;
    }

    private async Task<(bool Ok, SyncItem Row)> Apply(SyncItem row)
    {
        using var client = new SourceServerClient(NullLogger<SourceServerClient>.Instance, new HttpClient(_source, disposeHandler: false), _server.Url, "0.0.0-test");
        var ok = await _task.ApplyRowAsync(row, new ScanSource(_server, client, 0), CancellationToken.None);
        return (ok, _table.GetByKey(Item)!);
    }

    private IEnumerable<string> FilesHere() => Directory.Exists(_folder.PathOf("library", "Film"))
        ? Directory.GetFiles(_folder.PathOf("library", "Film")).Select(f => Path.GetFileName(f)!).Order()
        : [];

    /// <summary>
    /// The source has the converted file ready.
    /// True: it lands under its own extension, the row notes both sizes, and the source is told it can drop the file.
    /// False: the next scan could not tell the copy from a changed file.
    /// </summary>
    [Fact]
    public async Task Ready_TakesTheConvertedFile()
    {
        var (ok, row) = await Apply(Queue());

        Assert.True(ok);
        Assert.Equal(["Film.mp4"], FilesHere());
        Assert.Equal(ConvertedBytes, File.ReadAllText(Here("Film.mp4")));
        Assert.Equal(Here("Film.mp4"), row.LocalPath);
        Assert.Equal(OriginalBytes.Length, row.SourceSize);
        Assert.Equal(ConvertedBytes.Length, row.ConvertedSize);
        Assert.Equal(OriginalBytes.Length, row.ConvertedFrom);
        Assert.Equal(new string('1', 32), row.OriginServerId);
        Assert.Equal(new ConversionRecord(OriginalBytes.Length, WantedFormat), row.Conversion);
        Assert.Contains("DELETE " + Asked + "/" + Job, _source.Requests);
        Assert.Equal(0, _source.CountOf("/Zooid/Peer/Items/" + Item + "/File"));
    }

    /// <summary>
    /// The source is still converting the file.
    /// True: the row stays queued with the reason, no retry is used, and nothing is written.
    /// False: a long conversion would use up the row's retries and give up on it.
    /// </summary>
    [Theory]
    [InlineData(ConversionState.Queued)]
    [InlineData(ConversionState.Working)]
    public async Task StillConverting_WaitsWithoutUsingARetry(ConversionState state)
    {
        _answer = new ConversionAnswer { State = state, Id = Job };

        var (ok, row) = await Apply(Queue(r => { r.RetryCount = 1; r.Status = SyncStatus.Errored; }));

        Assert.False(ok);
        Assert.Equal(SyncStatus.Queued, row.Status);
        Assert.Equal(1, row.RetryCount);
        Assert.True(ConversionWaiter.Waits(row));
        Assert.Empty(FilesHere());
        Assert.Equal(Here("Film.mkv"), row.LocalPath);
    }

    /// <summary>
    /// The source could not convert the file.
    /// True: the row fails with the source's reason and counts a retry.
    /// False: the title would be missing with nothing to say why.
    /// </summary>
    [Fact]
    public async Task ConversionFailed_ErrorsWithTheReason()
    {
        _answer = new ConversionAnswer { State = ConversionState.Failed, Id = Job, Reason = "bad stream" };

        var (ok, row) = await Apply(Queue());

        Assert.False(ok);
        Assert.Equal(SyncStatus.Errored, row.Status);
        Assert.Equal(1, row.RetryCount);
        Assert.Contains("bad stream", ReasonText.English(row.Reason), StringComparison.Ordinal);
    }

    /// <summary>
    /// The source does not offer conversion, the profile keeps originals, the file fits already, or the row is a copy kept from a link.
    /// True: the original arrives, and a source that does not offer conversion is never asked for it.
    /// False: a title would wait for a conversion nobody makes.
    /// </summary>
    [Theory]
    [InlineData("not offered")]
    [InlineData("profile")]
    [InlineData("fits")]
    [InlineData("kept")]
    public async Task NothingToConvert_TakesTheOriginal(string why)
    {
        Offers(why != "not offered");
        _ = why == "profile" ? _config.Configuration.TakesEverything() : _config.Configuration.AsModern();
        _answer = new ConversionAnswer { State = ConversionState.Original };

        var (ok, row) = await Apply(Queue(r => r.Kept = why == "kept" ? KeptReason.Hand : KeptReason.None));

        Assert.True(ok);
        Assert.Equal(["Film.mkv"], FilesHere());
        Assert.False(row.IsConverted);
        Assert.Equal(why == "fits" ? 1 : 0, _source.CountOf(Asked));
    }

    /// <summary>
    /// The source holds a converted copy itself and passes it on.
    /// True: it arrives as it is and is marked as converted, with no original size.
    /// False: it would be converted twice, or read as an original by the servers that sync with this one.
    /// </summary>
    [Fact]
    public async Task SourceHoldsAConvertedCopy_IsPassedOnAsItIs()
    {
        _source.OnJson("/Zooid/Peer/Copies", "{\"Copies\":[{\"Path\":\"/src/Film/Film.mkv\",\"OriginServerId\":\"" + new string('9', 32) + "\",\"Converted\":true}]}");

        var (ok, row) = await Apply(Queue());

        Assert.True(ok);
        Assert.Equal(0, _source.CountOf(Asked));
        Assert.Equal(OriginalBytes.Length, row.ConvertedSize);
        Assert.False(row.ConvertedForHere);
        Assert.Equal(new string('9', 32), row.OriginServerId);
    }

    /// <summary>
    /// A file here is replaced by one with another extension, in either direction.
    /// True: the new file takes its place, the old one is gone, and subtitles beside it stay.
    /// False: the title would show twice, once in each format.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Replacing_RemovesTheOldExtension(bool toConverted)
    {
        var (old, made) = toConverted ? ("Film.mkv", "Film.mp4") : ("Film.mp4", "Film.mkv");
        _folder.Write(Path.Combine("library", "Film", old), "older");
        _folder.Write(Path.Combine("library", "Film", "Film.en.srt"));
        Offers(toConverted);

        var (ok, row) = await Apply(Queue(r =>
        {
            r.LocalPath = Here(old);
            r.LocalItemId = "x";
            r.ConvertedSize = toConverted ? 0 : 5;
            r.ConvertedFrom = toConverted ? 0 : 3;
        }));

        Assert.True(ok);
        Assert.Equal(["Film.en.srt", made], FilesHere());
        Assert.Equal(Here(made), row.LocalPath);
        Assert.Equal(toConverted, row.IsConverted);
        Assert.Null(row.LocalItemId);
    }

    /// <summary>
    /// A converted copy is replaced while the Recycling bin is on.
    /// True: the old file goes to the bin.
    /// False: a file the user can restore in every other case would be gone.
    /// </summary>
    [Fact]
    public async Task Replacing_WithRecyclingBin_KeepsTheOldFileThere()
    {
        _config.Configuration.EnableRecyclingBin = true;
        _config.Configuration.RecyclingBinPath = _folder.Folder("bin");
        _folder.Write(Path.Combine("library", "Film", "Film.mkv"), "older");

        var (ok, _) = await Apply(Queue());

        Assert.True(ok);
        Assert.Equal(["Film.mp4"], FilesHere());
        Assert.Equal("older", File.ReadAllText(Assert.Single(Directory.GetFiles(_folder.PathOf("bin"), "*", SearchOption.AllDirectories))));
    }

    /// <summary>
    /// The converted file arrives damaged.
    /// True: the row fails as it was, and the file already here is untouched.
    /// False: a broken file would replace a good one, or the row would point at a file that never came.
    /// </summary>
    [Fact]
    public async Task DamagedDownload_KeepsTheFileHereAndTheRow()
    {
        _pieces = "something";
        _folder.Write(Path.Combine("library", "Film", "Film.mkv"), "older");

        var (ok, row) = await Apply(Queue());

        Assert.False(ok);
        Assert.Equal(SyncStatus.Errored, row.Status);
        Assert.Equal(["Film.mkv"], FilesHere());
        Assert.Equal(Here("Film.mkv"), row.LocalPath);
        Assert.False(row.IsConverted);
    }

    /// <summary>
    /// Another file already has the name the converted copy would get, as another row's or as a file nobody tracks.
    /// True: the original is taken, and the other file is left alone.
    /// False: a conversion would overwrite a different title's file.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NameTaken_TakesTheOriginal(bool tracked)
    {
        _folder.Write(Path.Combine("library", "Film", "Film.mp4"), "someone else's");
        if (tracked)
        {
            _table.Upsert(new SyncItem { SourceLibraryId = "lib", LocalLibraryId = "here", SourceItemId = new string('b', 32), SourcePath = "/src/Film/Film.mp4", LocalPath = Here("Film.mp4"), Status = SyncStatus.Synced, StatusDate = DateTime.UtcNow, SourceCreateDate = DateTime.UtcNow, ServerKey = "a" });
        }

        var (ok, row) = await Apply(Queue());

        Assert.True(ok);
        Assert.Equal(["Film.mkv", "Film.mp4"], FilesHere());
        Assert.Equal("someone else's", File.ReadAllText(Here("Film.mp4")));
        Assert.False(row.IsConverted);
    }

    /// <summary>
    /// The source names an extension no converted copy has, one that would lead out of the folder among them.
    /// True: the original is taken, and nothing is written under that name.
    /// False: another server could choose where a file is written here.
    /// </summary>
    [Theory]
    [InlineData("/../../evil.mp4")]
    [InlineData(".exe")]
    [InlineData(".flac")]
    public async Task UnknownExtension_TakesTheOriginal(string extension)
    {
        _answer.Extension = extension;

        var (ok, _) = await Apply(Queue());

        Assert.True(ok);
        Assert.Equal(["Film.mkv"], FilesHere());
    }

    /// <summary>
    /// A converted copy already here is queued again though its original has not changed.
    /// True: the row settles with no question to the source and no download.
    /// False: a restart or a retry would fetch every converted file again.
    /// </summary>
    [Fact]
    public async Task AlreadyHere_SettlesWithoutAsking()
    {
        _folder.Write(Path.Combine("library", "Film", "Film.mp4"), ConvertedBytes);

        var (ok, row) = await Apply(Queue(r =>
        {
            r.LocalPath = Here("Film.mp4");
            r.ConvertedSize = ConvertedBytes.Length;
            r.ConvertedFrom = OriginalBytes.Length;
        }));

        Assert.True(ok);
        Assert.True(row.ConvertedForHere);
        Assert.Equal(0, _source.CountOf(Asked));
    }

    /// <summary>
    /// A has the original and converts, and C holds a copy already in the wanted format.
    /// True: C's copy arrives, the row still follows A's original, and A converts nothing.
    /// False: A would convert what the pool has, or the row would follow a converted copy as if it were the original.
    /// </summary>
    [Fact]
    public async Task CopyElsewhere_InTheWantedFormat_IsTaken()
    {
        var other = Other("c", Held("c"));

        var (ok, row) = await Apply(Queue());

        Assert.True(ok);
        Assert.Equal(CopyBytes, File.ReadAllText(Here("Film.mp4")));
        Assert.Equal((Item, "/src/Film/Film.mkv", (long)OriginalBytes.Length, "a", new string('1', 32)), (row.SourceItemId, row.SourcePath, row.SourceSize, row.ServerKey, row.OriginServerId));
        Assert.Equal((CopyBytes.Length, OriginalBytes.Length), ((int)row.ConvertedSize, (int)row.ConvertedFrom));
        Assert.Equal(new ConversionRecord(OriginalBytes.Length, WantedFormat), row.Conversion);
        Assert.Equal(0, _source.CountOf(Asked));
        Assert.DoesNotContain(other.Requests, r => r.StartsWith("DELETE", StringComparison.Ordinal));
    }

    /// <summary>
    /// C took its converted copy from B, so C does not know what container A's original has.
    /// True: the record that came along says it was made from A's original, and the copy is taken.
    /// False: a file that passed through two servers would lose how it was made, and be converted again.
    /// </summary>
    [Fact]
    public async Task CopyPassedOnTwice_IsStillKnown()
    {
        var copy = Held("c");
        copy.OriginalPath = null;
        Other("c", copy);

        var (ok, row) = await Apply(Queue());

        Assert.True(ok);
        Assert.Equal(CopyBytes, File.ReadAllText(Here("Film.mp4")));
        Assert.Equal(new ConversionRecord(OriginalBytes.Length, WantedFormat), row.Conversion);
        Assert.Equal(0, _source.CountOf(Asked));
    }

    /// <summary>
    /// C's copy was made from an older original, comes from another server's film, has no record of how it was made, or has another size than C says.
    /// True: it is never kept, and A converts its own original.
    /// False: an outdated or unrelated film would replace the right one, here and on every server after this one.
    /// </summary>
    [Theory]
    [InlineData("older original")]
    [InlineData("other origin")]
    [InlineData("no record")]
    [InlineData("other size")]
    [InlineData("bad extension")]
    public async Task CopyElsewhere_NotOfThisOriginal_IsNeverKept(string why)
    {
        var copy = Held("c", madeFrom: why == "older original" ? OriginalBytes.Length - 1 : null, origin: why == "other origin" ? new string('9', 32) : null);
        copy.Conversion = why == "no record" ? null : copy.Conversion;
        copy.Size += why == "other size" ? 1 : 0;
        copy.Path = why == "bad extension" ? "/c/Film/Film.exe" : copy.Path;
        Other("c", copy);

        var (ok, row) = await Apply(Queue());

        Assert.True(ok);
        Assert.Equal(["Film.mp4"], FilesHere());
        Assert.Equal(ConvertedBytes, File.ReadAllText(Here("Film.mp4")));
        Assert.Equal(ConvertedBytes.Length, row.ConvertedSize);
    }

    /// <summary>
    /// A does not convert. C and D hold copies in other formats, and each fallback is set.
    /// True: the size decides, or the rank, by which the original comes from A, which ranks first.
    /// False: the setting would do nothing, or a server that cannot convert would be waited for.
    /// </summary>
    [Theory]
    [InlineData(SourceFallback.FirstAvailable, OriginalBytes, false)]
    [InlineData(SourceFallback.HighestQuality, CopyBytes, true)]
    [InlineData(SourceFallback.SmallestFile, OriginalBytes, false)]
    public async Task OnlyOtherFormats_TheFallbackDecides(SourceFallback fallback, string expected, bool converted)
    {
        Offers(false);
        _config.Configuration.ConversionFallback = fallback;
        Other("c", Held("c", "other format"));

        var (ok, row) = await Apply(Queue());

        Assert.True(ok);
        Assert.Equal(expected, File.ReadAllText(row.LocalPath!));
        Assert.Equal(converted ? "other format" : null, row.Conversion?.Format);
    }

    /// <summary>
    /// A does not convert, and C holds a copy in other settings. Each server says what is inside its file, or A does not.
    /// True: Closest takes the file with fewer parts outside the profile, the better ranked one on a tie, and a described file before an unknown one.
    /// False: a file the players here cannot read would arrive while a better one is there.
    /// </summary>
    [Theory]
    [InlineData("hevc", "dts", "h264", "opus", true)]
    [InlineData("h264", "aac", "hevc", "opus", false)]
    [InlineData("h264", "aac", "hevc", "aac", false)]
    [InlineData(null, null, "hevc", "opus", true)]
    public async Task OnlyOtherFormats_ClosestTakesTheBestFit(string? video, string? audio, string copyVideo, string copyAudio, bool converted)
    {
        static string Inside(string id, string path, string codec, string sound)
            => $$"""{"Items":[{"Id":"{{id}}","Type":"Movie","Path":"{{path}}","MediaSources":[{"Id":"{{id}}","Path":"{{path}}","Size":1000,"MediaStreams":[{"Type":"Video","Codec":"{{codec}}","Height":1080,"Width":1920,"VideoRange":"SDR"},{"Type":"Audio","Codec":"{{sound}}","Index":1}]}]}],"TotalRecordCount":1}""";
        Offers(false);
        _source.OnJson("/Zooid/Peer/Catalog/Items", video is null ? """{"Items":[],"TotalRecordCount":0}""" : Inside(Item, "/src/Film/Film.mkv", video, audio!));
        Other("c", Held("c", "other format")).OnJson("/Zooid/Peer/Catalog/Items", Inside(Copied, "/c/Film/Film.mp4", copyVideo, copyAudio));

        var (ok, row) = await Apply(Queue());

        Assert.True(ok);
        Assert.Equal(converted ? "other format" : null, row.Conversion?.Format);
    }

    /// <summary>
    /// The profile keeps originals, and C holds a converted copy.
    /// True: the original arrives from A, and C is not even asked.
    /// False: a server that wants originals would be given a converted copy.
    /// </summary>
    [Fact]
    public async Task OriginalProfile_NeverTakesACopy()
    {
        Other("c", Held("c"));
        _config.Configuration.TakesEverything();
        _config.Configuration.ConversionFallback = SourceFallback.HighestQuality;

        var (ok, row) = await Apply(Queue());

        Assert.True(ok);
        Assert.Equal(OriginalBytes, File.ReadAllText(Here("Film.mkv")));
        Assert.False(row.IsConverted);
        Assert.Empty(_others.Created);
    }

    /// <summary>
    /// A is busy, and C has the original and converts too. C is asked, and by the next try C is the busier one.
    /// True: C is asked again, and A never converts the same film.
    /// False: each try would go to the other server, and both would convert it.
    /// </summary>
    [Fact]
    public async Task AskedServer_KeepsTheJob()
    {
        _source.OnJson("/Zooid/Peer/Copies", JsonSerializer.Serialize(new PeerCopiesResponse { Load = new PeerLoad { Conversions = 2 } }));
        var original = new PeerCopy { Path = "/c/Film/Film.mkv", OriginServerId = new string('1', 32), ItemId = Copied, Size = OriginalBytes.Length };
        var load = new PeerLoad();
        var other = Other("c", null, converts: true);
        other.On("/Zooid/Peer/Copies", _ => TaskSourceHandler.Json(JsonSerializer.Serialize(new PeerCopiesResponse { Copies = [original], Load = load, ReaderRating = ReaderRating.High })));
        other.OnJson("/Zooid/Peer/Items/" + Copied + "/Converted", JsonSerializer.Serialize(new ConversionAnswer { State = ConversionState.Working, Id = Job }));

        await Apply(Queue());
        Assert.Equal("c", _asks.ServerFor(Item));

        load = new PeerLoad { Conversions = 9 };
        _source.OnJson("/Zooid/Peer/Copies", "{\"Copies\":[],\"ReaderRating\":\"High\"}");
        await Apply(_table.GetByKey(Item)!);

        Assert.Equal(0, _source.CountOf(Asked));
        Assert.Equal(2, other.CountOf("/Zooid/Peer/Items/" + Copied + "/Converted"));
    }

    /// <summary>
    /// C does not answer at all.
    /// True: A converts the file as if C were not there.
    /// False: one server that is off would stop every download.
    /// </summary>
    [Fact]
    public async Task OtherServerDown_ChangesNothing()
    {
        Other("c", null).On("/Zooid/Peer/Copies", _ => throw new HttpRequestException("down"));

        var (ok, row) = await Apply(Queue());

        Assert.True(ok);
        Assert.Equal(ConvertedBytes.Length, row.ConvertedSize);
    }
}
