using System;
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
using Jellyfin.Plugin.Zooid.Services.Clients;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using Jellyfin.Plugin.Zooid.Services.ContentSync.Downloads;
using Jellyfin.Plugin.Zooid.Services.ContentSync.Tables;
using Jellyfin.Plugin.Zooid.Services.Conversion;
using Jellyfin.Plugin.Zooid.Services.Database;
using Jellyfin.Plugin.Zooid.Services.Files;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Jellyfin.Plugin.Zooid.Utilities;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Conversion;

/// <summary>Collecting the files a source was still converting when this server first asked.</summary>
public sealed class ConversionWaiterTests : IDisposable
{
    private readonly SyncTempFolder _folder = new("convert-waiter");
    private readonly SyncDatabase _database;
    private readonly ContentSyncTableManager _table;
    private readonly FakeConfigManager _config;
    private readonly TaskClientFactory _clients = new();
    private readonly ServiceProvider _services;
    private readonly ConversionWaiter _waiter;
    private readonly ConversionAsks _asks = new();
    private ConversionState _state = ConversionState.Working;
    private int _asked;

    public ConversionWaiterTests()
    {
        _database = new SyncDatabase(NullLogger<SyncDatabase>.Instance, _folder.Root);
        _table = new ContentSyncTableManager(new FixedProvider(_database), NullLogger<ContentSyncTableManager>.Instance);
        _config = new FakeConfigManager(_folder.PathOf("tmp"));
        _config.Configuration.EnableContentSync = true;
        _config.Configuration.MinimumFreeDiskSpaceGb = 0;
        _config.Configuration.ConversionProfile = ConversionProfile.Compatible;
        _config.Configuration.Servers.Add(new SourceServer
        {
            Key = "a",
            Url = "http://waiter-" + Guid.NewGuid().ToString("N") + ":8096",
            Identity = new ConnectionIdentity { Accepted = true, ServerId = new string('1', 32) },
            Mode = ServerMode.Pull,
            LibraryMappings = { new LibraryMapping { SourceLibraryId = "lib", LocalLibraryId = "here", SourceRootPath = "/src", LocalRootPath = _folder.Folder("library") } }
        });
        _clients.HandlerFor("a").OnJson("/Zooid/Peer/Capabilities", "{\"Features\":[\"Convert\"]}").OnJson("/Zooid/Peer/Copies", "{\"Copies\":[]}");
        _services = new ServiceCollection()
            .AddSingleton(typeof(ILogger<>), typeof(NullLogger<>))
            .AddSingleton<IPluginConfigurationManager>(_config)
            .AddSingleton(_table)
            .AddSingleton(_asks)
            .AddSingleton<ISourceServerClientFactory>(_clients)
            .AddSingleton(new DownloadService(NullLogger<DownloadService>.Instance))
            .AddSingleton(InterfaceStub.Create<ILibraryManager>().Proxy)
            .AddSingleton(InterfaceStub.Create<ILibraryMonitor>().Proxy)
            .BuildServiceProvider();
        _waiter = new ConversionWaiter(_services, _config, _clients, _asks, NullLogger<ConversionWaiter>.Instance, TimeProvider.System);
    }

    public void Dispose()
    {
        _waiter.Dispose();
        _services.Dispose();
        _database.Dispose();
        _folder.Dispose();
    }

    private SyncItem Row(int number, string? reason = null)
    {
        var id = number.ToString("x32", System.Globalization.CultureInfo.InvariantCulture);
        var route = "/Zooid/Peer/Items/" + id + "/Converted";
        _clients.HandlerFor("a")
            .On(route, _ =>
            {
                _asked++;
                return TaskSourceHandler.Json(JsonSerializer.Serialize(new ConversionAnswer { State = _state, Id = id, Size = 4, SourceSize = 9, Extension = ".mp4" }));
            })
            .On(route + "/" + id, _ => new HttpResponseMessage(HttpStatusCode.NoContent))
            .On(route + "/" + id + "/File", _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes("made")) })
            .On(route + "/" + id + "/Pieces", _ =>
            {
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes("made"));
                var list = PieceList.HashAsync(stream, CancellationToken.None).GetAwaiter().GetResult();
                var answer = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(list.ToBytes()) };
                answer.Headers.Add("X-Zooid-File-Id", list.FileId);
                return answer;
            });
        _table.Upsert(new SyncItem
        {
            SourceLibraryId = "lib",
            LocalLibraryId = "here",
            SourceItemId = id,
            SourcePath = $"/src/Film {number}/Film.mkv",
            SourceSize = 9,
            SourceCreateDate = DateTime.UtcNow,
            LocalPath = _folder.PathOf("library", $"Film {number}", "Film.mkv"),
            Status = SyncStatus.Queued,
            StatusDate = DateTime.UtcNow,
            ServerKey = "a",
            Reason = reason ?? ReasonText.Of("RowConverting", "A")
        });
        return _table.GetByKey(id)!;
    }

    /// <summary>
    /// A file is still being converted, then ready.
    /// True: the row waits untouched until it is ready and is then downloaded.
    /// False: a converted file would be made and never collected.
    /// </summary>
    [Fact]
    public async Task Collect_DownloadsOnceReady()
    {
        var row = Row(1);

        Assert.Equal(0, await _waiter.CollectAsync(CancellationToken.None));
        Assert.True(ConversionWaiter.Waits(_table.GetByKey(row.SourceItemId)!));

        _state = ConversionState.Ready;
        Assert.Equal(1, await _waiter.CollectAsync(CancellationToken.None));
        Assert.Equal(SyncStatus.Synced, _table.GetByKey(row.SourceItemId)!.Status);
        Assert.Equal("made", File.ReadAllText(_folder.PathOf("library", "Film 1", "Film.mp4")));
    }

    /// <summary>
    /// Many files wait, among rows that are queued for other reasons.
    /// True: only the first few that wait are asked about.
    /// False: a source would get a request for every title each time, or plain downloads would start outside a run.
    /// </summary>
    [Fact]
    public async Task Collect_AsksAboutTheFirstFewThatWait()
    {
        Row(1, string.Empty);
        foreach (var number in Enumerable.Range(2, 8))
        {
            Row(number);
        }

        await _waiter.CollectAsync(CancellationToken.None);

        Assert.Equal(ConversionWaiter.AskedPerServer, _asked);
    }

    /// <summary>
    /// The source is away, or Content is off.
    /// True: the rows keep waiting as they are.
    /// False: an outage would use up retries, or files would arrive with Content off.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Collect_SourceAwayOrContentOff_LeavesTheRows(bool away)
    {
        var row = Row(1);
        _state = ConversionState.Ready;
        _config.Configuration.EnableContentSync = away;
        if (away)
        {
            _clients.HandlerFor("a").On("/Zooid/Peer/Capabilities", _ => throw new HttpRequestException("gone"));
        }

        Assert.Equal(0, await _waiter.CollectAsync(CancellationToken.None));

        var kept = _table.GetByKey(row.SourceItemId)!;
        Assert.True(ConversionWaiter.Waits(kept));
        Assert.Equal(0, kept.RetryCount);
    }

    /// <summary>
    /// The source turned conversion off while a file was waited for.
    /// True: the original is downloaded in its place.
    /// False: the title would wait for good.
    /// </summary>
    [Fact]
    public async Task Collect_SourceStoppedConverting_TakesTheOriginal()
    {
        var row = Row(1);
        _clients.HandlerFor("a").OnJson("/Zooid/Peer/Capabilities", "{\"Features\":[]}")
            .On("/Zooid/Peer/Items/" + row.SourceItemId + "/File", _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[9]) })
            .On("/Zooid/Peer/Items/" + row.SourceItemId + "/Pieces", _ => new HttpResponseMessage(HttpStatusCode.Accepted));

        Assert.Equal(1, await _waiter.CollectAsync(CancellationToken.None));
        Assert.True(File.Exists(_folder.PathOf("library", "Film 1", "Film.mkv")));
        Assert.False(_table.GetByKey(row.SourceItemId)!.IsConverted);
    }

    /// <summary>
    /// The server that was asked is no longer connected.
    /// True: another one is picked through the download step, and then keeps the job.
    /// False: the row would wait for a server that is gone, or be asked of a new one each time.
    /// </summary>
    [Fact]
    public async Task Collect_ServerAskedIsGone_PicksAnotherAndKeepsIt()
    {
        var row = Row(1);
        _asks.Keep(row.SourceItemId, "b");

        await _waiter.CollectAsync(CancellationToken.None);
        Assert.Equal((1, "a"), (_asked, _asks.ServerFor(row.SourceItemId)));

        await _waiter.CollectAsync(CancellationToken.None);
        Assert.Equal((2, "a"), (_asked, _asks.ServerFor(row.SourceItemId)));
    }
}
