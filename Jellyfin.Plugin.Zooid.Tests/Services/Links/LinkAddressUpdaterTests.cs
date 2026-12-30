using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Services.Links;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Links;

/// <summary>
/// A content scan brings the address in every link of this plugin up to date and touches nothing else.
/// </summary>
public sealed class LinkAddressUpdaterTests : IDisposable
{
    private const string Old = "http://127.0.0.1:8097/Zooid/Videos/a?k=s";
    private readonly LinkTestTable _store = new();
    private readonly LinkFakeRegistry _registry = new();
    private readonly LinkFiles _files;
    private readonly ILibraryManager _library;
    private readonly InterfaceStub _libraryStub;
    private readonly Movie _movie = new() { Id = Guid.NewGuid(), ShortcutPath = Old };

    /// <summary>
    /// Initializes a new instance of the <see cref="LinkAddressUpdaterTests"/> class.
    /// </summary>
    public LinkAddressUpdaterTests()
    {
        _files = LinkTestFiles.Create(_store.Folder);
        (_library, _libraryStub) = InterfaceStub.Create<ILibraryManager>();
        _libraryStub.Answer(nameof(ILibraryManager.FindByPath), _ => _movie);
        _libraryStub.Answer(nameof(ILibraryManager.UpdateItemAsync), _ => Task.CompletedTask);
    }

    /// <inheritdoc />
    public void Dispose() => _store.Dispose();

    /// <summary>
    /// A link holding another port or secret gets the current address of its kind, in the .strm and in the item Jellyfin keeps.
    /// True: the link plays right after the scan, transcodes included.
    /// False: Jellyfin would go on asking for an address nothing answers.
    /// </summary>
    /// <param name="source">The file's path on the source.</param>
    /// <param name="route">The route the link should name.</param>
    [Theory]
    [InlineData("/src/Film.mkv", "/Zooid/Videos/a?k=")]
    [InlineData("/src/Song.flac", "/Zooid/Audio/a?k=")]
    public async Task UpdateAsync_OldAddress_IsRewritten(string source, string route)
    {
        var path = _store.Media("Film.strm");
        await File.WriteAllTextAsync(path, Old + "\n");
        _store.Table.Upsert(LinkTestTable.Row("a", path, sourcePath: source));

        var updated = await Updater().UpdateAsync(CancellationToken.None);

        Assert.Equal(1, updated);
        Assert.Contains(route, LinkFiles.ReadUrl(path), StringComparison.Ordinal);
        Assert.Equal(LinkFiles.ReadUrl(path), _movie.ShortcutPath);
        Assert.Equal(0, await Updater().UpdateAsync(CancellationToken.None));
    }

    /// <summary>
    /// A missing .strm and a .strm that holds someone else's address are left as they are.
    /// True: a scan never writes a file the user removed or made.
    /// False: a removed link would come back, or a user's own .strm would be lost.
    /// </summary>
    /// <param name="content">What the .strm holds, or null for no file.</param>
    [Theory]
    [InlineData(null)]
    [InlineData("http://radio.example.com/live")]
    public async Task UpdateAsync_NotOurLink_IsLeftAlone(string? content)
    {
        var path = _store.Media("Film.strm");
        if (content is not null)
        {
            await File.WriteAllTextAsync(path, content);
        }

        _store.Table.Upsert(LinkTestTable.Row("a", path));

        var updated = await Updater().UpdateAsync(CancellationToken.None);

        Assert.Equal(0, updated);
        Assert.Equal(content, File.Exists(path) ? await File.ReadAllTextAsync(path) : null);
        Assert.Equal(Old, _movie.ShortcutPath);
    }

    /// <summary>
    /// The service refuses missing arguments.
    /// True: the mistake is named where it was made.
    /// False: a null would fail in the middle of a scan.
    /// </summary>
    [Fact]
    public void Constructor_NullArguments_Throw()
    {
        var logger = NullLogger<LinkAddressUpdater>.Instance;

        Assert.Throws<ArgumentNullException>(() => new LinkAddressUpdater(null!, _registry, _store.Table, _library, logger));
        Assert.Throws<ArgumentNullException>(() => new LinkAddressUpdater(_files, null!, _store.Table, _library, logger));
        Assert.Throws<ArgumentNullException>(() => new LinkAddressUpdater(_files, _registry, null!, _library, logger));
        Assert.Throws<ArgumentNullException>(() => new LinkAddressUpdater(_files, _registry, _store.Table, null!, logger));
        Assert.Throws<ArgumentNullException>(() => new LinkAddressUpdater(_files, _registry, _store.Table, _library, null!));
    }

    private LinkAddressUpdater Updater() => new(_files, _registry, _store.Table, _library, NullLogger<LinkAddressUpdater>.Instance);
}
