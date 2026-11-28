using System;
using System.Collections.Generic;
using System.IO;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Services.Catalog;
using Jellyfin.Plugin.Zooid.Services.Links;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Links;

/// <summary>
/// The link policy must allow a stream only for a file this server holds in a library offered to the connection,
/// as the connection's Plays as user when it has one, within the limits set for that connection.
/// </summary>
public sealed class LinkPolicyTests : IDisposable
{
    private const string Viewer = "viewer-on-the-linking-server";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "zooid-linkpolicy-" + Guid.NewGuid().ToString("N"));
    private readonly string _file;
    private readonly User _user = new("plays-as", "Default", "Default");
    private readonly LinkSessions _sessions = new();
    private readonly FakeConfigManager _config = new();
    private readonly Movie _movie;
    private BaseItem? _item;
    private User? _found;

    /// <summary>
    /// Initializes a new instance of the <see cref="LinkPolicyTests"/> class.
    /// </summary>
    public LinkPolicyTests()
    {
        Directory.CreateDirectory(_dir);
        _file = Path.Combine(_dir, "Film.mkv");
        File.WriteAllText(_file, "video");
        _movie = new Movie { Id = Guid.NewGuid(), Path = _file };
        _item = _movie;
        _found = _user;
        _user.SetPermission(PermissionKind.EnableMediaPlayback, true);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    /// <summary>
    /// The policy and its check refuse missing services and a missing server entry.
    /// True: the mistake is named where it was made.
    /// False: a stream check with no caller would fail with no hint of the cause.
    /// </summary>
    [Fact]
    public void Members_NullArguments_Throw()
    {
        var (library, _) = InterfaceStub.Create<ILibraryManager>();
        var (users, _) = InterfaceStub.Create<IUserManager>();
        var catalog = Catalog(library, users);

        Assert.Throws<ArgumentNullException>(() => new LinkPolicy(null!, users, catalog, _sessions));
        Assert.Throws<ArgumentNullException>(() => new LinkPolicy(library, null!, catalog, _sessions));
        Assert.Throws<ArgumentNullException>(() => new LinkPolicy(library, users, null!, _sessions));
        Assert.Throws<ArgumentNullException>(() => new LinkPolicy(library, users, catalog, null!));
        Assert.Throws<ArgumentNullException>(() => Policy().Check(null!, Guid.NewGuid(), null, probe: true));
    }

    /// <summary>
    /// An id that names nothing, a folder, an item with no path, or a file gone from disk is refused as no longer on the source.
    /// True: only a file this server can read is ever streamed.
    /// False: a stale id would start a stream that fails halfway, or a folder would be opened as a file.
    /// </summary>
    /// <param name="kind">What the id names.</param>
    [Theory]
    [InlineData("nothing")]
    [InlineData("folder")]
    [InlineData("nopath")]
    [InlineData("gone")]
    public void Check_NoFileToStream_IsRefused(string kind)
    {
        _item = kind switch
        {
            "nothing" => null,
            "folder" => new Folder { Path = _dir },
            "nopath" => new Movie(),
            _ => new Movie { Path = Path.Combine(_dir, "Gone.mkv") }
        };

        var verdict = Policy().Check(Peer(), Guid.NewGuid(), null, probe: true);

        Assert.False(verdict.Allowed);
        Assert.Equal("the file is no longer on the source", verdict.Reason);
        Assert.Null(verdict.Item);
    }

    /// <summary>
    /// A file outside every library offered to the connection is refused, for a probe and a play alike.
    /// True: a connection reads only the libraries this server offers it.
    /// False: a connection could stream any file here by guessing its ID.
    /// </summary>
    /// <param name="probe">Whether the request is the probe.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Check_FileNotOffered_IsRefused(bool probe)
    {
        var peer = Peer();
        peer.OfferedLibraryIds = new List<string> { Guid.NewGuid().ToString("N") };

        var verdict = Policy().Check(peer, _movie.Id, Viewer, probe);

        Assert.False(verdict.Allowed);
        Assert.Equal("the file is in a library the source does not offer you", verdict.Reason);
    }

    /// <summary>
    /// A probe is allowed for the item alone, with no viewer, when the Plays as user can see it.
    /// True: the calling server can read a new link's media info before anyone plays it.
    /// False: no link could be probed until someone pressed play.
    /// </summary>
    [Fact]
    public void Check_Probe_AllowsTheItemOnly()
    {
        var verdict = Policy().Check(Peer(), _movie.Id, Viewer, probe: true);

        Assert.True(verdict.Allowed);
        Assert.Same(_movie, verdict.Item);
        Assert.Null(verdict.ViewerId);
        Assert.Null(verdict.Reason);
    }

    /// <summary>
    /// A play that names no viewer, or a viewer ID longer than any this plugin makes, is refused.
    /// True: every stream is counted under a viewer.
    /// False: a stream with no viewer would escape the per viewer limit.
    /// </summary>
    /// <param name="viewer">The viewer the request names.</param>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0123456789012345678901234567890123456789012345678901234567890123456789")]
    public void Check_PlayWithoutAViewer_IsRefused(string? viewer)
    {
        var verdict = Policy().Check(Peer(), _movie.Id, viewer, probe: false);

        Assert.False(verdict.Allowed);
        Assert.Equal("the request names no viewer", verdict.Reason);
    }

    /// <summary>
    /// A Plays as user who no longer exists, or who is disabled, is refused, probe or not.
    /// True: disabling the account a connection plays as stops its link streams.
    /// False: a deleted or disabled account could still stream through another server.
    /// </summary>
    /// <param name="exists">Whether the Plays as user still exists.</param>
    /// <param name="probe">Whether the request is the probe.</param>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Check_PlaysAsMissingOrDisabled_IsRefused(bool exists, bool probe)
    {
        _user.SetPermission(PermissionKind.IsDisabled, true);
        _found = exists ? _user : null;

        var verdict = Policy().Check(Peer(), _movie.Id, Viewer, probe);

        Assert.False(verdict.Allowed);
        Assert.Equal("the account you play as on the source is missing or disabled", verdict.Reason);
    }

    /// <summary>
    /// The connection's own Plays as wins, and the plugin's Plays as stands in when the connection sets none.
    /// True: one setting covers every connection, and a connection can still play as someone else.
    /// False: a connection with no Plays as would skip the plugin's user and its rights.
    /// </summary>
    [Fact]
    public void Check_NoConnectionPlaysAs_UsesThePluginsPlaysAs()
    {
        var peer = Peer();
        peer.PlaysAsUserId = string.Empty;
        _config.Configuration.PlaysAsUserId = _user.Id.ToString("N");
        _user.SetPermission(PermissionKind.EnableMediaPlayback, false);

        var verdict = Policy().Check(peer, _movie.Id, Viewer, probe: false);

        Assert.Equal("the account you play as on the source may not play media", verdict.Reason);
    }

    /// <summary>
    /// A Plays as user who may not play media is refused.
    /// True: the source's own playback permission holds for links.
    /// False: an account barred from playback could watch everything through another server.
    /// </summary>
    [Fact]
    public void Check_PlaysAsMayNotPlay_IsRefused()
    {
        _user.SetPermission(PermissionKind.EnableMediaPlayback, false);

        var verdict = Check();

        Assert.False(verdict.Allowed);
        Assert.Equal("the account you play as on the source may not play media", verdict.Reason);
    }

    /// <summary>
    /// A download needs the Plays as user's download permission as well as playback, and a play does not.
    /// True: the source's own download permission holds for downloads through links.
    /// False: an account barred from downloading could save files through another server, or be refused playback.
    /// </summary>
    /// <param name="mayDownload">Whether the Plays as user may download here.</param>
    /// <param name="download">Whether the request is a download.</param>
    /// <param name="allowed">Whether it is allowed.</param>
    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public void Check_Download_NeedsDownloadPermission(bool mayDownload, bool download, bool allowed)
    {
        _user.SetPermission(PermissionKind.EnableContentDownloading, mayDownload);

        var verdict = Policy().Check(Peer(), _movie.Id, Viewer, probe: false, download: download);

        Assert.Equal(allowed, verdict.Allowed);
        Assert.Equal(allowed ? null : "the account you play as on the source may not download media", verdict.Reason);
    }

    /// <summary>
    /// The media probe cannot download a file.
    /// True: a download always runs for a viewer the source counts.
    /// False: a download asked for as a probe would skip every limit.
    /// </summary>
    [Fact]
    public void Check_ProbeDownload_IsRefused()
    {
        var verdict = Policy().Check(Peer(), _movie.Id, null, probe: true, download: true);

        Assert.False(verdict.Allowed);
        Assert.Equal("a media probe cannot download a file", verdict.Reason);
    }

    /// <summary>
    /// A play the Plays as user may make is allowed, and the verdict names the item and the viewer.
    /// True: the stream is counted under the viewer the linking server named.
    /// False: an allowed stream would run with no viewer, uncounted and unlimited.
    /// </summary>
    [Fact]
    public void Check_PlaysAsMayPlay_IsAllowedForTheViewer()
    {
        var verdict = Check();

        Assert.True(verdict.Allowed);
        Assert.Same(_movie, verdict.Item);
        Assert.Equal(Viewer, verdict.ViewerId);
    }

    /// <summary>
    /// With no Plays as user anywhere, an offered file is allowed with no user checks, downloads included.
    /// True: a connection set up without a Plays as user still plays what it is offered.
    /// False: every link to such a server would be refused, or user rights would apply to nobody.
    /// </summary>
    [Fact]
    public void Check_NoPlaysAs_AllowsOfferedFiles()
    {
        var peer = Peer();
        peer.PlaysAsUserId = string.Empty;
        _found = null;

        var play = Policy().Check(peer, _movie.Id, Viewer, probe: false);
        var download = Policy().Check(peer, _movie.Id, Viewer, probe: false, download: true);

        Assert.True(play.Allowed);
        Assert.True(download.Allowed);
    }

    /// <summary>
    /// A file above the Plays as user's remote bitrate limit is refused only when the connection honors that limit.
    /// True: the setting decides whether Jellyfin's own bitrate limit applies to links.
    /// False: the limit would be ignored when on, or enforced when off.
    /// </summary>
    /// <param name="honor">Whether the connection honors the bitrate limit.</param>
    /// <param name="bitrate">The file's bitrate.</param>
    /// <param name="allowed">Whether the stream is allowed.</param>
    [Theory]
    [InlineData(true, 8_000_001, false)]
    [InlineData(true, 8_000_000, true)]
    [InlineData(false, 80_000_000, true)]
    public void Check_BitrateLimit_FollowsTheSetting(bool honor, int bitrate, bool allowed)
    {
        _user.RemoteClientBitrateLimit = 8_000_000;
        _movie.TotalBitrate = bitrate;
        var peer = Peer();
        peer.LinkHonorBitrateLimit = honor;

        var verdict = Policy().Check(peer, _movie.Id, Viewer, probe: false);

        Assert.Equal(allowed, verdict.Allowed);
        Assert.Equal(allowed ? null : "the file's bitrate is above the 8 Mbps the source allows your account", verdict.Reason);
    }

    /// <summary>
    /// A connection at its stream limit is refused a new stream, but not a request of one already running, nor a cache download.
    /// True: the limit holds for new viewers while seeking and caching carry on.
    /// False: a viewer would be cut off by their own stream, or the limit would not hold at all.
    /// </summary>
    /// <param name="sameStream">Whether the running stream is this viewer's stream of this item.</param>
    /// <param name="watching">Whether someone is watching.</param>
    /// <param name="allowed">Whether the stream is allowed.</param>
    [Theory]
    [InlineData(false, true, false)]
    [InlineData(true, true, true)]
    [InlineData(false, false, true)]
    public void Check_ServerStreamLimit_CountsOnlyNewStreams(bool sameStream, bool watching, bool allowed)
    {
        var peer = Peer();
        peer.LinkMaxStreams = 1;
        using var running = _sessions.Open(peer.Key, sameStream ? Viewer : "someone-else", _movie.Id);

        var verdict = Policy().Check(peer, _movie.Id, Viewer, probe: false, watching);

        Assert.Equal(allowed, verdict.Allowed);
        if (!allowed)
        {
            Assert.Contains("at once and all are in use", verdict.Reason, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// A viewer at the connection's per viewer limit is refused a new stream, while another viewer is not.
    /// True: one person on the linking server cannot take every stream the connection is allowed.
    /// False: the limit would hold for nobody, or stop every viewer once one reached it.
    /// </summary>
    /// <param name="viewer">The viewer asking.</param>
    /// <param name="allowed">Whether the stream is allowed.</param>
    [Theory]
    [InlineData(Viewer, false)]
    [InlineData("another-viewer", true)]
    public void Check_ViewerStreamLimit_HoldsEachViewer(string viewer, bool allowed)
    {
        var peer = Peer();
        peer.LinkMaxStreamsPerViewer = 1;
        using var running = _sessions.Open(peer.Key, Viewer, Guid.NewGuid());

        var verdict = Policy().Check(peer, _movie.Id, viewer, probe: false);

        Assert.Equal(allowed, verdict.Allowed);
        Assert.Equal(allowed ? null : "the source allows each viewer 1 stream at once and all are in use", verdict.Reason);
    }

    private LinkVerdict Check() => Policy().Check(Peer(), _movie.Id, Viewer, probe: false);

    private SourceServer Peer() => new()
    {
        Key = "peer",
        Name = "Peer",
        IsEnabled = true,
        Mode = ServerMode.Push,
        AllowLinking = true,
        PlaysAsUserId = _user.Id.ToString("N"),
        OfferedLibraryIds = new List<string> { _movie.Id.ToString("N") }
    };

    private CatalogService Catalog(ILibraryManager library, IUserManager users)
    {
        var (dtos, _) = InterfaceStub.Create<IDtoService>();
        return new CatalogService(library, dtos, users, _config);
    }

    private LinkPolicy Policy()
    {
        var (library, libraryStub) = InterfaceStub.Create<ILibraryManager>();
        libraryStub.Answer(nameof(ILibraryManager.GetItemById), _ => _item);
        libraryStub.Answer(nameof(ILibraryManager.GetCollectionFolders), _ => new List<Folder>());
        var (users, usersStub) = InterfaceStub.Create<IUserManager>();
        usersStub.Answer(nameof(IUserManager.GetUserById), args => _found is not null && (Guid)args[0]! == _found.Id ? _found : null);
        return new LinkPolicy(library, users, Catalog(library, users), _sessions);
    }
}
