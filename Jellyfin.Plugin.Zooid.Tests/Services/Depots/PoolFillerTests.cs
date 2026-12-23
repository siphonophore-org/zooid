using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.ContentSync;
using Jellyfin.Plugin.Zooid.Models.ContentSync.Configuration;
using Jellyfin.Plugin.Zooid.Models.Depots;
using Jellyfin.Plugin.Zooid.Services.Depots;
using Jellyfin.Plugin.Zooid.Services.Files;
using Jellyfin.Plugin.Zooid.Services.Links;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Depots;

/// <summary>
/// A pool fill must take a file only once it matches its source's piece list, resume a read that drops, wait while a link
/// streams from this server, keep to its speed, room, and Monthly data, and skip a file its source cannot vouch for yet.
/// </summary>
public sealed class PoolFillerTests : IDisposable
{
    private const string ItemId = "11111111111111111111111111111111";
    private static readonly (string, double, PoolReason) Title = ("SRC|/films/A", 0.6, PoolReason.New);

    private readonly string _location = Path.Combine(Path.GetTempPath(), "zooid-fill-" + Guid.NewGuid().ToString("N"));
    private readonly FakeConfigManager _config = new();
    private readonly ManualTimeProvider _time = new();
    private readonly LinkSessions _sessions;
    private DateTime _sessionClock = new(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
    private readonly List<TimeSpan> _waits = new();
    private readonly SourceServer _source = new() { Key = "src", Url = "http://src", Identity = new ConnectionIdentity { ServerId = "SRC", Accepted = true } };
    private readonly LinkCache _cache;
    private readonly PoolAllowance _allowance;
    private PoolSourceHandler _handler = new(Bytes(5000));
    private Action? _onWait;

    /// <summary>
    /// Initializes a new instance of the <see cref="PoolFillerTests"/> class, with a 1 GB cache, half of it for an online pool.
    /// </summary>
    public PoolFillerTests()
    {
        _sessions = new LinkSessions(() => _sessionClock);
        _config.Configuration.LinkCacheSizing = LinkCacheSizing.Fixed;
        _config.Configuration.LinkCacheSizeGb = 1;
        _config.Configuration.PoolSharePercent = 50;
        _cache = new LinkCache(_config, Path.Combine(_location, LinkCache.DefaultFolder), NullLogger<LinkCache>.Instance, () => DateTime.UtcNow);
        _config.Configuration.PoolMarker = _cache.Pool()!.SetUp();
        _allowance = new PoolAllowance(Path.Combine(_location, PoolAllowance.FileName), _config, _time, NullLogger<PoolAllowance>.Instance);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _handler.Dispose();
        if (Directory.Exists(_location))
        {
            Directory.Delete(_location, true);
        }
    }

    private static byte[] Bytes(int length)
    {
        var bytes = new byte[length];
        new Random(length).NextBytes(bytes);
        return bytes;
    }

    private PoolStore Pool => _cache.Pool()!;

    private SyncItem Row(long? size = null) => new() { SourceItemId = ItemId, SourcePath = "/films/A/A.MKV", SourceSize = size ?? _handler.Data.Length, ServerKey = "src" };

    private PoolFiller Filler() => new(_config, new LinkStubClientFactory(_handler), _cache, _allowance, _sessions, _time, NullLogger<PoolFiller>.Instance, (wait, _) =>
    {
        _waits.Add(wait);
        _onWait?.Invoke();
        return Task.CompletedTask;
    });

    private int FileRequests => _handler.Requests.Count(r => r.Path.StartsWith("/Zooid/Content/File/", StringComparison.Ordinal));

    /// <summary>
    /// A file is filled into the pool under its source's File ID, with its source, item, title, score, and reason, and no part file is left.
    /// True: a holder holds a checked copy it can name in its holdings.
    /// False: the pool would hold files nobody can match to a link.
    /// </summary>
    [Fact]
    public async Task FillAsync_FillsAndRecordsTheFile()
    {
        var ended = await Filler().FillAsync(Pool, _source, Row(), Title, CancellationToken.None);

        Assert.Equal(PoolFill.Filled, ended);
        var entry = Assert.Single(Pool.List());
        Assert.Equal((_handler.Pieces.FileId, "SRC", ItemId, "SRC|/films/A", ".mkv"), (entry.FileId, entry.FromServerId, entry.SourceItemId, entry.TitleId, entry.Extension));
        Assert.Equal((0.6, PoolReason.New), (entry.Score, entry.Reason));
        Assert.Equal(_handler.Data, File.ReadAllBytes(Pool.PathFor(entry.FileId)!));
        Assert.Equal(0, Pool.PartBytes());
        Assert.Equal(_handler.Data.Length, _allowance.UsedBytes());
    }

    /// <summary>
    /// A file the pool already holds is not asked for again.
    /// True: each run fills only what is missing.
    /// False: every run would download the whole pool again.
    /// </summary>
    [Fact]
    public async Task FillAsync_AlreadyHeld_AsksNothing()
    {
        await Filler().FillAsync(Pool, _source, Row(), Title, CancellationToken.None);
        var asked = _handler.Requests.Count;

        Assert.Equal(PoolFill.Held, await Filler().FillAsync(Pool, _source, Row(), Title, CancellationToken.None));
        Assert.Equal(asked, _handler.Requests.Count);
    }

    /// <summary>
    /// A source still making its piece list leaves the file for a later run, and nothing downloads.
    /// True: every held file can be checked by a linking server.
    /// False: a holder would serve bytes no source vouches for.
    /// </summary>
    [Fact]
    public async Task FillAsync_NoPieceListYet_Waits()
    {
        _handler.PiecesPending = true;

        Assert.Equal(PoolFill.Waiting, await Filler().FillAsync(Pool, _source, Row(), Title, CancellationToken.None));
        Assert.Equal(0, FileRequests);
    }

    /// <summary>
    /// A file whose bytes do not match the piece list is thrown away.
    /// True: a corrupt download never enters the pool.
    /// False: a holder would serve a broken copy to every linking server.
    /// </summary>
    [Fact]
    public async Task FillAsync_BytesDoNotMatch_Fails()
    {
        var wrong = (byte[])_handler.Data.Clone();
        wrong[10] ^= 1;
        _handler.Served = wrong;

        Assert.Equal(PoolFill.Failed, await Filler().FillAsync(Pool, _source, Row(), Title, CancellationToken.None));
        Assert.Empty(Pool.List());
        Assert.Equal(0, Pool.PartBytes());
    }

    /// <summary>
    /// A read that drops partway is asked for again from where it stopped, under the first answer's validator.
    /// True: a long fill survives a dropped connection without starting over.
    /// False: every drop would download the file again from the start.
    /// </summary>
    [Fact]
    public async Task FillAsync_DroppedRead_Resumes()
    {
        _handler.CutFirstAfter = 1000;

        Assert.Equal(PoolFill.Filled, await Filler().FillAsync(Pool, _source, Row(), Title, CancellationToken.None));
        var files = _handler.Requests.Where(r => r.Path.StartsWith("/Zooid/Content/File/", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, files.Count);
        Assert.Equal("bytes=1000-", files[1].Range);
    }

    /// <summary>
    /// A fill waits while a link streams from this server, and goes on once it ends.
    /// True: a play from this server never shares its bandwidth with a fill.
    /// False: a viewer would buffer while the pool fills.
    /// </summary>
    [Fact]
    public async Task FillAsync_WhileALinkStreams_Waits()
    {
        var stream = _sessions.Open("peer", "viewer", Guid.NewGuid());
        _onWait = () =>
        {
            stream.Dispose();
            _sessionClock += LinkSessions.Linger + TimeSpan.FromSeconds(1);
        };

        var ended = await Filler().FillAsync(Pool, _source, Row(), Title, CancellationToken.None);

        Assert.Equal(PoolFill.Filled, ended);
        Assert.Equal(new[] { PoolFiller.PauseCheck }, _waits);
        Assert.Equal(0, _sessions.Count());
    }

    /// <summary>
    /// With Pool fill speed set, a fill waits as its bytes pass the speed.
    /// True: fills keep to the speed the admin set.
    /// False: a fill would take the whole line.
    /// </summary>
    [Fact]
    public async Task FillAsync_PoolFillSpeed_Throttles()
    {
        _handler.Dispose();
        _handler = new PoolSourceHandler(Bytes(400_000));
        _config.Configuration.PoolFillSpeedMbps = 1;

        Assert.Equal(PoolFill.Filled, await Filler().FillAsync(Pool, _source, Row(), Title, CancellationToken.None));
        Assert.Contains(_waits, w => w > TimeSpan.Zero && w != PoolFiller.PauseCheck);
    }

    /// <summary>
    /// A file larger than the pool's share gets no room and downloads nothing.
    /// True: the pool never passes its share of Cache size.
    /// False: a fill would push the cache past its size.
    /// </summary>
    [Fact]
    public async Task FillAsync_NoRoom_DownloadsNothing()
    {
        var size = 600L * 1024 * 1024;
        var hashes = Enumerable.Range(0, PieceList.PieceCount(size)).Select(i => new byte[32]).ToList();
        _handler.Pieces = new PieceList(size, hashes);

        Assert.Equal(PoolFill.NoRoom, await Filler().FillAsync(Pool, _source, Row(size), Title, CancellationToken.None));
        Assert.Equal(0, FileRequests);
    }

    /// <summary>
    /// Once Monthly data is used up, a fill asks nothing.
    /// True: a metered line stops at the limit until the 1st.
    /// False: fills would run past the monthly data the admin allows.
    /// </summary>
    [Fact]
    public async Task FillAsync_DataUsedUp_StopsBeforeAsking()
    {
        _config.Configuration.MonthlyDataGb = 1;
        _allowance.Take(int.MaxValue);

        Assert.Equal(PoolFill.DataReached, await Filler().FillAsync(Pool, _source, Row(), Title, CancellationToken.None));
        Assert.Empty(_handler.Requests);
    }

    /// <summary>
    /// Monthly data that runs out partway through a file keeps its part file, which the tidy leaves, and the next month's fill picks up from its end.
    /// True: a metered line never pays twice for the bytes of one file.
    /// False: every month would download the start of the same file again and throw it away.
    /// </summary>
    [Fact]
    public async Task FillAsync_DataRunsOutPartway_KeepsAndResumesThePart()
    {
        _handler.Dispose();
        _handler = new PoolSourceHandler(Bytes(400_000));
        _config.Configuration.MonthlyDataGb = 1;
        _allowance.Take((int)(_allowance.LimitBytes - 1000));

        Assert.Equal(PoolFill.DataReached, await Filler().FillAsync(Pool, _source, Row(), Title, CancellationToken.None));
        var kept = Assert.Single(Pool.KeptParts());
        Assert.Equal((_handler.Pieces.FileId, "SRC|/films/A", "SRC", ItemId, "\"v1\""), (kept.FileId, kept.TitleId, kept.FromServerId, kept.SourceItemId, kept.Validator));
        var stopped = Pool.PartBytes();
        Assert.InRange(stopped, 1000, _handler.Data.Length - 1);

        Pool.Tidy();
        Assert.Equal(stopped, Pool.PartBytes());

        _time.Advance(TimeSpan.FromDays(31));
        Assert.Equal(PoolFill.Filled, await Filler().FillAsync(Pool, _source, Row(), Title, CancellationToken.None));
        Assert.Equal("bytes=" + stopped + "-", _handler.Requests.Last(r => r.Path.StartsWith("/Zooid/Content/File/", StringComparison.Ordinal)).Range);
        Assert.Equal(_handler.Data, File.ReadAllBytes(Pool.PathFor(_handler.Pieces.FileId)!));
        Assert.Equal(_handler.Data.Length - stopped, _allowance.UsedBytes());
        Assert.Empty(Pool.KeptParts());
        Assert.Equal(0, Pool.PartBytes());
    }

    /// <summary>
    /// The last bytes of a file finish it even when they pass Monthly data.
    /// True: a file whose bytes all arrived goes into the pool.
    /// False: a whole file would wait a month for nothing.
    /// </summary>
    [Fact]
    public async Task FillAsync_DataRunsOutOnTheLastBytes_Fills()
    {
        _config.Configuration.MonthlyDataGb = 1;
        _allowance.Take((int)(_allowance.LimitBytes - 10));

        Assert.Equal(PoolFill.Filled, await Filler().FillAsync(Pool, _source, Row(), Title, CancellationToken.None));
        Assert.Empty(Pool.KeptParts());
    }

    /// <summary>
    /// A kept part file of an item whose file changed on the source is deleted when the item is filled again.
    /// True: a part of a file that no longer exists does not sit on the disk.
    /// False: every change on the source would leave a part file behind for good.
    /// </summary>
    [Fact]
    public async Task FillAsync_ItemChanged_DropsTheOldKeptPart()
    {
        File.WriteAllBytes(Pool.PartPathFor("9-old"), new byte[9]);
        Pool.KeepPart(new PoolPart { FileId = "9-old", TitleId = "SRC|/films/A", FromServerId = "SRC", SourceItemId = ItemId, Validator = "\"v0\"" });

        Assert.Equal(PoolFill.Filled, await Filler().FillAsync(Pool, _source, Row(), Title, CancellationToken.None));
        Assert.Empty(Pool.KeptParts());
        Assert.False(File.Exists(Pool.PartPathFor("9-old")));
    }

    /// <summary>
    /// A source that does not answer in time fails only that file, and a file request that times out is tried again.
    /// True: one slow server costs one file, and the run goes on to the next.
    /// False: a timeout would end the whole pool fill as if someone had stopped it.
    /// </summary>
    [Fact]
    public async Task FillAsync_SourceTimesOut_FailsOrRetriesOnlyThatFile()
    {
        _handler.PiecesTimeOut = true;
        var noList = await Filler().FillAsync(Pool, _source, Row(), Title, CancellationToken.None);
        _handler.PiecesTimeOut = false;
        _handler.FirstFileTimesOut = true;

        var retried = await Filler().FillAsync(Pool, _source, Row(), Title, CancellationToken.None);

        Assert.Equal((PoolFill.Failed, PoolFill.Filled), (noList, retried));
        Assert.Equal(2, FileRequests);
    }
}
