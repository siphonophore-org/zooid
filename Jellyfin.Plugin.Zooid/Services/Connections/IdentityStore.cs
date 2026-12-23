using System;
using System.IO;
using Jellyfin.Plugin.Zooid.Models.Connections;
using Jellyfin.Plugin.Zooid.Services;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Siphonophore.Stolon;
using Jellyfin.Plugin.Zooid.Utilities;

namespace Jellyfin.Plugin.Zooid.Services.Connections;

/// <summary>
/// Keeps this server's identity in its own encrypted file beside <c>sync.db</c>, so resetting the database never changes it.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class IdentityStore
{
    /// <summary>The identity file's name inside Zooid's data folder.</summary>
    public const string FileName = "zooid-identity.json";

    private readonly object _lock = new();
    private readonly ProtectedJsonFileStore<ServerIdentity> _file;
    private readonly string _path;
    private readonly TimeProvider _time;
    private readonly ILogger<IdentityStore> _logger;
    private ServerIdentity? _current;

    /// <summary>
    /// Initializes a new instance of the <see cref="IdentityStore"/> class.
    /// </summary>
    /// <param name="paths">Gives Jellyfin's data folder.</param>
    /// <param name="secrets">Encrypts the file.</param>
    /// <param name="time">The clock.</param>
    /// <param name="logger">Writes log entries.</param>
    public IdentityStore(IApplicationPaths paths, SecretProtector secrets, TimeProvider time, ILogger<IdentityStore> logger)
        : this(Path.Combine((paths ?? throw new ArgumentNullException(nameof(paths))).DataPath, "zooid", FileName), secrets, time, logger)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="IdentityStore"/> class at a given file.
    /// </summary>
    /// <param name="path">The identity file.</param>
    /// <param name="secrets">Encrypts the file.</param>
    /// <param name="time">The clock.</param>
    /// <param name="logger">Writes log entries.</param>
    public IdentityStore(string path, SecretProtector secrets, TimeProvider time, ILogger<IdentityStore> logger)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(secrets);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _path = path;
        _file = new ProtectedJsonFileStore<ServerIdentity>(path, secrets, logger);
        _time = time;
        _logger = logger;
    }

    /// <summary>
    /// Gets this server's identity, making one the first time.
    /// </summary>
    /// <returns>The identity.</returns>
    /// <exception cref="InvalidOperationException">The file exists but cannot be read, so a new identity would silently cut every connection.</exception>
    public ServerIdentity Get()
    {
        lock (_lock)
        {
            if (_current is not null)
            {
                return _current;
            }

            var readable = _file.TryLoad(out var loaded);
            if (readable && loaded.IsComplete)
            {
                _current = loaded;
                return loaded;
            }

            // A file that cannot be read, or holds half an identity, is never replaced quietly, since a new identity cuts every connection.
            if (!readable || (File.Exists(_path) && new FileInfo(_path).Length > 0))
            {
                _logger.LogError("This server's identity file {Path} cannot be read. Make a new identity under Troubleshooting to connect again", _path);
                throw new ReasonException(TranslationKeys.ErrorIdentityUnreadable);
            }

            var made = IdentityKeys.Create(_time.GetUtcNow().UtcDateTime);
            _file.Save(made);
            _current = made;
            _logger.LogInformation("Made this server's identity {ServerId}", PublicIdentity.Of(made).ServerId);
            return made;
        }
    }

    /// <summary>
    /// Gets this server's ID.
    /// </summary>
    /// <returns>The server ID.</returns>
    public string ServerId() => PublicIdentity.Of(Get()).ServerId;

    /// <summary>
    /// Replaces the identity with a new one. Every connection must accept the new one by hand.
    /// </summary>
    /// <returns>The new identity.</returns>
    public ServerIdentity Renew()
    {
        lock (_lock)
        {
            var made = IdentityKeys.Create(_time.GetUtcNow().UtcDateTime);
            _file.Save(made);
            _current = made;
            _logger.LogWarning("Made a new identity {ServerId}. Every connection must accept it again", PublicIdentity.Of(made).ServerId);
            return made;
        }
    }
}
