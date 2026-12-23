using System;
using System.IO;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Siphonophore.Stolon;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Connections;

/// <summary>
/// The identity store must keep one identity across restarts and never replace an unreadable one quietly.
/// </summary>
public sealed class IdentityStoreTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "zooid-identity-" + Guid.NewGuid().ToString("N"));

    private string FilePath => Path.Combine(_folder, IdentityStore.FileName);

    private IdentityStore Store() =>
        new(FilePath, new SecretProtector("tests", NullLogger.Instance), new ManualTimeProvider(), NullLogger<IdentityStore>.Instance);

    /// <inheritdoc />
    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, true);
        }
    }

    /// <summary>
    /// A second store on the same file reads the same identity.
    /// True: a restart keeps every connection.
    /// False: each restart would make a new server ID.
    /// </summary>
    [Fact]
    public void Get_AfterRestart_SameIdentity()
    {
        var first = Store().ServerId();

        Assert.Equal(first, Store().ServerId());
    }

    /// <summary>
    /// A file that exists but cannot be opened is reported, and not taken for a first start.
    /// True: a denied or locked file keeps the identity every connection knows.
    /// False: a new identity would take its place and cut every connection.
    /// </summary>
    [Fact]
    public void Get_FileCannotBeOpened_Throws()
    {
        var id = Store().ServerId();
        using (new FileStream(FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.ThrowsAny<InvalidOperationException>(() => Store().Get());
        }

        Assert.Equal(id, Store().ServerId());
    }

    /// <summary>
    /// An unreadable file is never replaced quietly.
    /// True: the admin is told and decides.
    /// False: a lost key ring would silently cut every connection.
    /// </summary>
    [Fact]
    public void Get_UnreadableFile_Throws()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(FilePath, "not json at all");

        Assert.ThrowsAny<InvalidOperationException>(() => Store().Get());
        Assert.Equal("not json at all", File.ReadAllText(FilePath));
    }

    /// <summary>
    /// Renewing gives a new server ID that a restart keeps.
    /// True: a leaked key can be replaced.
    /// False: a renewal would be lost on restart.
    /// </summary>
    [Fact]
    public void Renew_NewIdThatPersists()
    {
        var store = Store();
        var before = store.ServerId();

        store.Renew();

        Assert.NotEqual(before, store.ServerId());
        Assert.Equal(store.ServerId(), Store().ServerId());
    }
}
