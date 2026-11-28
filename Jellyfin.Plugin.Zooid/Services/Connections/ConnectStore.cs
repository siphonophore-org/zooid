using System;
using System.IO;
using Jellyfin.Plugin.Zooid.Models.Connections;
using Jellyfin.Plugin.Zooid.Services;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.Connections;

/// <summary>
/// Keeps join codes, joins, and introductions still being made, in an encrypted file beside the identity.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class ConnectStore
{
    /// <summary>The file's name inside Zooid's data folder.</summary>
    public const string FileName = "zooid-connect.json";

    private readonly ProtectedJsonFileStore<ConnectState> _file;

    /// <summary>
    /// Initializes a new instance of the <see cref="ConnectStore"/> class.
    /// </summary>
    /// <param name="paths">Gives Jellyfin's data folder.</param>
    /// <param name="secrets">Encrypts the file.</param>
    /// <param name="logger">Writes log entries.</param>
    public ConnectStore(IApplicationPaths paths, SecretProtector secrets, ILogger<ConnectStore> logger)
        : this(Path.Combine((paths ?? throw new ArgumentNullException(nameof(paths))).DataPath, "zooid", FileName), secrets, logger)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ConnectStore"/> class at a given file.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <param name="secrets">Encrypts the file.</param>
    /// <param name="logger">Writes log entries.</param>
    public ConnectStore(string path, SecretProtector secrets, ILogger<ConnectStore> logger)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(secrets);
        _file = new ProtectedJsonFileStore<ConnectState>(path, secrets, logger);
    }

    /// <summary>
    /// Reads the state.
    /// </summary>
    /// <returns>A copy of the state.</returns>
    public ConnectState Load() => _file.Load();

    /// <summary>
    /// Changes the state under the file's lock.
    /// </summary>
    /// <param name="change">The change to make.</param>
    /// <returns>The state after the change.</returns>
    public ConnectState Update(Action<ConnectState> change) => _file.Update(change);
}
