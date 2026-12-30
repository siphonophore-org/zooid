using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.History;
using Jellyfin.Plugin.Zooid.Services.Clients;
using Jellyfin.Plugin.Zooid.Services.History;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Entities;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.History;

/// <summary>
/// Two servers must keep a matched pair of users in step, and never read, name, or change anyone else.
/// </summary>
public sealed class HistorySyncTests : IDisposable
{
    private static readonly DateTime Noon = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
    private static readonly HistoryState Watched = new(true, 1, 0, Noon, null);
    private static readonly HistoryState Halfway = new(false, 0, 500, Noon.AddDays(1), null);

    private readonly HistoryNode _a = new("/a/films");
    private readonly HistoryNode _b = new("/b/films");
    private readonly User _alice;
    private readonly User _secret;
    private readonly User _bob;
    private readonly User _other;
    private readonly BaseItem _filmA;
    private readonly BaseItem _filmB;

    /// <summary>
    /// Initializes a new instance of the <see cref="HistorySyncTests"/> class, with Alice offered by A and matched with Bob on B.
    /// </summary>
    public HistorySyncTests()
    {
        HistoryNode.Connect(_a, _b);
        (_alice, _secret) = (_a.AddUser("alice"), _a.AddUser("secret-a"));
        (_bob, _other) = (_b.AddUser("bob"), _b.AddUser("secret-b"));
        (_filmA, _filmB) = (_a.AddFilm("One"), _b.AddFilm("One"));
        _a.OfferUser(_alice);
        _b.Match(_alice, _bob);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _a.Dispose();
        _b.Dispose();
    }

    /// <summary>
    /// A first sync brings each side what the other has, for the matched pair only, and a second one changes nothing.
    /// True: both users end up with both films, and nobody else is touched or named.
    /// False: history would go one way only, or another user's history would leak or change.
    /// </summary>
    [Fact]
    public async Task RunAsync_FirstSync_GoesBothWaysForThePairOnly()
    {
        var (secondA, secondB) = (_a.AddFilm("Two"), _b.AddFilm("Two"));
        _a.Set(_alice, _filmA, Watched);
        _b.Set(_bob, secondB, Halfway);
        _a.Set(_secret, secondA, Watched);
        _b.Set(_other, _filmB, Halfway);

        await Full();
        _b.Called.Clear();
        await Full();

        Assert.Equal(Watched, _b.Get(_bob, _filmB));
        Assert.Equal(Halfway, _a.Get(_alice, secondA));
        Assert.Equal(HistoryState.Untouched, _a.Get(_secret, _filmA));
        Assert.Equal(HistoryState.Untouched, _b.Get(_other, secondB));
        Assert.DoesNotContain(SourceServerClient.HistoryApplyPath, _b.Called);
        Assert.All(_b.Traffic, t =>
        {
            Assert.DoesNotContain("secret", t, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(_secret.Id.ToString("N"), t, StringComparison.Ordinal);
            Assert.DoesNotContain(_other.Id.ToString("N"), t, StringComparison.Ordinal);
            Assert.DoesNotContain(_bob.Id.ToString("N"), t, StringComparison.Ordinal);
        });
    }

    /// <summary>
    /// The offered list names only offered users, and none while history sync is off there.
    /// True: an admin sees just the users that server chose to offer.
    /// False: every user's name would be readable by any connection.
    /// </summary>
    [Fact]
    public void Users_NamesOnlyOfferedUsers()
    {
        Assert.Equal(new[] { "alice" }, _a.Offer.Users(_a.Entry).Select(u => u.Name));

        _a.Config.Configuration.EnableHistorySync = false;
        Assert.Empty(_a.Offer.Users(_a.Entry));
    }

    /// <summary>
    /// A user who is not offered can be neither read nor written, whatever ID the caller sends.
    /// True: knowing a user's ID gives a connection nothing.
    /// False: a connection could read or rewrite anyone's history.
    /// </summary>
    [Fact]
    public async Task RunAsync_UserNotOffered_IsRefused()
    {
        _b.Entry.HistoryMatches.Clear();
        _b.Match(_secret, _bob);
        _a.Set(_secret, _filmA, Watched);
        _b.Set(_bob, _filmB, Halfway);

        Assert.Equal(1, await Full());

        Assert.Equal(Halfway, _b.Get(_bob, _filmB));
        Assert.Equal(Watched, _a.Get(_secret, _filmA));
        Assert.Null(_a.Offer.Read(_a.Entry, new HistoryQuery { UserId = _secret.Id.ToString("N") }));
        Assert.Null(_a.Offer.Apply(_a.Entry, new HistoryProposals { UserId = _secret.Id.ToString("N") }));
        Assert.NotNull(_b.Sync.ProblemOf(Jellyfin.Plugin.Zooid.Services.History.HistorySync.KeyOf(_b.Entry, _b.Entry.HistoryMatches[0])));
    }

    /// <summary>
    /// Films outside the offered libraries are neither listed nor written, by path or by ID.
    /// True: history follows the same limits as the files.
    /// False: a connection could learn of films it was never offered.
    /// </summary>
    [Fact]
    public async Task RunAsync_FilmOutsideOfferedLibrary_StaysPrivate()
    {
        var hidden = _a.AddFilm("Hidden", offered: false);
        var here = _b.AddFilm("Hidden");
        _a.Set(_alice, hidden, Watched);

        await Full();
        _b.Set(_bob, here, Halfway);
        await Full();
        var forced = _a.Offer.Apply(_a.Entry, new HistoryProposals { UserId = _alice.Id.ToString("N"), Items = { new HistoryProposal { ItemId = hidden.Id.ToString("N"), Expected = Watched, Proposed = Halfway } } });

        Assert.Equal(Watched, _a.Get(_alice, hidden));
        Assert.False(Assert.Single(forced!).Applied);
        Assert.DoesNotContain(_b.Traffic, t => t.Contains(hidden.Id.ToString("N"), StringComparison.Ordinal));
    }

    /// <summary>
    /// After the first sync a change on either side carries over without reading everything, unwatching included.
    /// True: each change costs a small request and nothing comes back undone.
    /// False: a film marked unwatched would turn watched again.
    /// </summary>
    [Fact]
    public async Task CarryAsync_LaterChanges_GoBothWays()
    {
        await _a.Worker.StartAsync(CancellationToken.None);
        await _b.Worker.StartAsync(CancellationToken.None);
        _a.Set(_alice, _filmA, Watched);
        await Settle();
        Assert.Equal(Watched, _b.Get(_bob, _filmB));

        _b.Set(_bob, _filmB, HistoryState.Untouched);
        await Settle();
        Assert.Equal(HistoryState.Untouched, _a.Get(_alice, _filmA));

        _a.Set(_alice, _filmA, Halfway);
        await Settle();
        Assert.Equal(Halfway, _b.Get(_bob, _filmB));
        Assert.Contains(SourceServerClient.HistoryChangedPath, _a.Called);
        await _a.Worker.StopAsync(CancellationToken.None);
        await _b.Worker.StopAsync(CancellationToken.None);
    }

    /// <summary>
    /// A play in progress and a user nobody syncs bring on nothing.
    /// True: a long film does not send a request every few seconds, and unsynced users leave no trace.
    /// False: the pool would be flooded, or changes of private users would be recorded.
    /// </summary>
    [Fact]
    public async Task CarryAsync_ProgressAndUnsyncedUsers_AreIgnored()
    {
        await _a.Worker.StartAsync(CancellationToken.None);
        _a.Set(_alice, _filmA, Halfway, UserDataSaveReason.PlaybackProgress);
        _a.Set(_secret, _filmA, Watched);
        await _a.Worker.CarryAsync(CancellationToken.None);
        await _a.Worker.StopAsync(CancellationToken.None);

        Assert.Equal(0, _a.Store.LastChange());
        Assert.Empty(_a.Called);
    }

    /// <summary>
    /// A film that changes there between the read and the write is merged again with what it holds then.
    /// True: a play that lands in between is kept.
    /// False: it would be overwritten by an older state.
    /// </summary>
    [Fact]
    public async Task RunAsync_ChangedInBetween_MergesAgain()
    {
        _b.Set(_bob, _filmB, Watched);
        _b.BeforeApply = () => _a.Set(_alice, _filmA, Halfway);

        await Full();

        Assert.Equal(Halfway, _a.Get(_alice, _filmA));
        Assert.Equal(Halfway, _b.Get(_bob, _filmB));
    }

    /// <summary>
    /// A film whose state Jellyfin lost gets it back from the other server.
    /// True: adding a file again restores its history.
    /// False: the loss would spread to the other server.
    /// </summary>
    [Fact]
    public async Task RunAsync_LostState_IsRestored()
    {
        _a.Set(_alice, _filmA, Watched);
        await Full();
        _a.Lose(_alice, _filmA);

        await Full();

        Assert.Equal(Watched, _a.Get(_alice, _filmA));
        Assert.Equal(Watched, _b.Get(_bob, _filmB));
    }

    /// <summary>
    /// Favorites stay put unless both servers sync them.
    /// True: a favorite carries only where both admins asked for it.
    /// False: one admin's switch would change the other server's favorites.
    /// </summary>
    /// <param name="there">Whether the offering server syncs favorites.</param>
    /// <param name="here">Whether the matching server does.</param>
    /// <param name="carried">Whether the favorite carries over.</param>
    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public async Task RunAsync_Favorites_NeedBothServers(bool there, bool here, bool carried)
    {
        _a.Config.Configuration.HistorySyncFavorites = there;
        _b.Config.Configuration.HistorySyncFavorites = here;
        _a.Set(_alice, _filmA, Watched with { Favorite = true });

        await Full();

        _b.Config.Configuration.HistorySyncFavorites = true;
        Assert.Equal(carried, _b.Get(_bob, _filmB).Favorite);
        Assert.True(_b.Get(_bob, _filmB).Played);
    }

    /// <summary>
    /// Offering and matching in both directions at once settles on one state with nothing left to send.
    /// True: two admins who both set it up get the same result as one.
    /// False: the two would write back and forth.
    /// </summary>
    [Fact]
    public async Task CarryAsync_MatchedBothWays_Settles()
    {
        _b.OfferUser(_bob);
        _a.Match(_bob, _alice);
        await _a.Worker.StartAsync(CancellationToken.None);
        await _b.Worker.StartAsync(CancellationToken.None);
        _a.Set(_alice, _filmA, Watched);
        _b.Set(_bob, _filmB, Halfway);
        await Settle();
        await Settle();
        var (lastA, lastB) = (_a.Store.LastChange(), _b.Store.LastChange());
        await Settle();

        Assert.Equal(_a.Get(_alice, _filmA), _b.Get(_bob, _filmB));
        Assert.Equal((lastA, lastB), (_a.Store.LastChange(), _b.Store.LastChange()));
        await _a.Worker.StopAsync(CancellationToken.None);
        await _b.Worker.StopAsync(CancellationToken.None);
    }

    /// <summary>
    /// More films than one page holds all sync.
    /// True: a large library syncs in full.
    /// False: everything past the first page would be left out.
    /// </summary>
    [Fact]
    public async Task RunAsync_ManyPages_SyncsEveryFilm()
    {
        var films = Enumerable.Range(0, HistoryQuery.MaxItems + 20).Select(i => (A: _a.AddFilm("Film " + i), B: _b.AddFilm("Film " + i))).ToList();
        films.ForEach(f => _a.Set(_alice, f.A, Watched));

        await Full();

        Assert.All(films, f => Assert.True(_b.Get(_bob, f.B).Played));
    }

    /// <summary>
    /// A removed match forgets its rows and the user's recorded changes.
    /// True: stopping a user leaves nothing behind.
    /// False: the History page would keep listing what they watched.
    /// </summary>
    [Fact]
    public async Task RunAsync_MatchRemoved_ForgetsItsRows()
    {
        _a.Set(_alice, _filmA, Watched);
        await Full();
        Assert.Equal(1, _b.Store.Counts().Total);

        _b.Entry.HistoryMatches.Clear();
        await Full();

        Assert.Equal(0, _b.Store.Counts().Total);
        Assert.Null(_b.Store.ChangedAt(_bob.Id, _filmB.Id));
    }

    /// <summary>
    /// History syncs only while both servers set Sync as their Direction, by the task and live, and is never read or named otherwise.
    /// True: either admin stops it for both by choosing Pull or Push, and the match says why while this server is set to Sync.
    /// False: history would move one way, or be told to a server that only takes or only gives.
    /// </summary>
    /// <param name="offering">The Direction on the server that offers the user.</param>
    /// <param name="matching">The Direction on the server that matched the user.</param>
    [Theory]
    [InlineData(ServerMode.Sync, ServerMode.Sync)]
    [InlineData(ServerMode.Pull, ServerMode.Sync)]
    [InlineData(ServerMode.Push, ServerMode.Sync)]
    [InlineData(ServerMode.Sync, ServerMode.Pull)]
    [InlineData(ServerMode.Sync, ServerMode.Push)]
    [InlineData(ServerMode.Push, ServerMode.Pull)]
    [InlineData(ServerMode.Pull, ServerMode.Push)]
    public async Task History_NeedsSyncOnBothServers(ServerMode offering, ServerMode matching)
    {
        (_a.Entry.Mode, _b.Entry.Mode) = (offering, matching);
        var both = offering == ServerMode.Sync && matching == ServerMode.Sync;
        await _a.Worker.StartAsync(CancellationToken.None);
        await _b.Worker.StartAsync(CancellationToken.None);
        var (secondA, secondB) = (_a.AddFilm("Two"), _b.AddFilm("Two"));
        _a.Set(_alice, _filmA, Watched);
        _b.Set(_bob, secondB, Halfway);
        await Settle();

        var failed = await Full();
        await _a.Worker.StopAsync(CancellationToken.None);
        await _b.Worker.StopAsync(CancellationToken.None);

        Assert.Equal(both ? Watched : HistoryState.Untouched, _b.Get(_bob, _filmB));
        Assert.Equal(both ? Halfway : HistoryState.Untouched, _a.Get(_alice, secondA));
        Assert.Equal(!both && matching == ServerMode.Sync ? 1 : 0, failed);
        Assert.Equal(failed == 1, _b.Sync.ProblemOf(HistorySync.KeyOf(_b.Entry, _b.Entry.HistoryMatches[0])) is not null);
        Assert.Equal(offering == ServerMode.Sync ? 1 : 0, _a.Offer.Users(_a.Entry).Count);
        Assert.Equal(matching == ServerMode.Sync, _b.Called.Count > 0);
        Assert.Equal(both, _b.Traffic.Concat(_a.Traffic).Any(t => t.Contains(".mkv", StringComparison.Ordinal)));
    }

    /// <summary>
    /// Setting the last of the two servers to Sync carries what both users did before it.
    /// True: a match kept through another Direction catches up without anyone choosing it again.
    /// False: only changes made after the switch would travel.
    /// </summary>
    /// <param name="offeringLast">Whether the server that offers the user switches last.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BothSetToSync_CatchesUp(bool offeringLast)
    {
        var last = offeringLast ? _a : _b;
        last.Entry.Mode = ServerMode.Pull;
        var (secondA, secondB) = (_a.AddFilm("Two"), _b.AddFilm("Two"));
        _a.Set(_alice, _filmA, Watched);
        _b.Set(_bob, secondB, Halfway);
        _b.Worker.SettingsChanged();
        await _b.Worker.CarryAsync(CancellationToken.None);

        last.Entry.Mode = ServerMode.Sync;
        _b.Worker.SettingsChanged();
        await _b.Worker.CarryAsync(CancellationToken.None);

        Assert.Equal(Watched, _b.Get(_bob, _filmB));
        Assert.Equal(Halfway, _a.Get(_alice, secondA));
    }

    /// <summary>
    /// A match with a side that was never read compares every file.
    /// True: progress that holds -1 for a side brings in what that side did before.
    /// False: it would be read from change -1 on, and older history would wait for the schedule.
    /// </summary>
    /// <param name="source">How far the other server's changes were read.</param>
    /// <param name="local">How far the changes here were read.</param>
    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, -1)]
    public async Task RunAsync_SideNeverRead_ComparesEverything(long source, long local)
    {
        var (secondA, secondB) = (_a.AddFilm("Two"), _b.AddFilm("Two"));
        _a.Set(_alice, _filmA, Watched);
        _b.Set(_bob, secondB, Halfway);
        _b.Store.SetProgress(HistorySync.KeyOf(_b.Entry, _b.Entry.HistoryMatches[0]), (source, local));

        await _b.Sync.RunAsync(false, null, null, CancellationToken.None);

        Assert.Equal(Watched, _b.Get(_bob, _filmB));
        Assert.Equal(Halfway, _a.Get(_alice, secondA));
    }

    /// <summary>
    /// A server that is not set to Sync refuses a write, whatever the caller sends.
    /// True: its own Direction protects its users' history.
    /// False: the other admin's Direction alone would decide.
    /// </summary>
    /// <param name="mode">The Direction of the server written to.</param>
    [Theory]
    [InlineData(ServerMode.Pull)]
    [InlineData(ServerMode.Push)]
    public void Apply_NotSync_WritesNothing(ServerMode mode)
    {
        _a.Entry.Mode = mode;

        var results = _a.Offer.Apply(_a.Entry, new HistoryProposals { UserId = _alice.Id.ToString("N"), Items = { new HistoryProposal { ItemId = _filmA.Id.ToString("N"), Expected = HistoryState.Untouched, Proposed = Watched } } });

        Assert.False(Assert.Single(results!).Applied);
        Assert.Equal(HistoryState.Untouched, _a.Get(_alice, _filmA));
    }

    private Task<int> Full() => _b.Sync.RunAsync(true, null, null, CancellationToken.None);

    private async Task Settle()
    {
        foreach (var node in new List<HistoryNode> { _a, _b, _a, _b })
        {
            await node.Worker.CarryAsync(CancellationToken.None);
        }
    }
}
