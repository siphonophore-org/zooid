using System;
using System.IO;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Microsoft.Extensions.Logging.Abstractions;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Tests.Fakes;

/// <summary>
/// Makes a server identity for a test. The identity is made and held in memory, and its file is removed at once.
/// </summary>
public static class TestIdentity
{
    /// <summary>
    /// Makes a new identity.
    /// </summary>
    /// <returns>The store, which keeps answering with the identity it made.</returns>
    public static IdentityStore Create()
    {
        var folder = Path.Combine(Path.GetTempPath(), "zooid-identity-" + Guid.NewGuid().ToString("N"));
        var store = new IdentityStore(Path.Combine(folder, IdentityStore.FileName), new SecretProtector("tests", NullLogger.Instance), TimeProvider.System, NullLogger<IdentityStore>.Instance);
        store.Get();
        try
        {
            Directory.Delete(folder, true);
        }
        catch (IOException)
        {
        }

        return store;
    }
}
