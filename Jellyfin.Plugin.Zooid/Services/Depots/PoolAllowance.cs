using System;
using System.Globalization;
using System.IO;
using Jellyfin.Plugin.Zooid.Models.Depots;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.Depots;

/// <summary>
/// Counts what pool fills and pool serving move each month against Monthly data. The count starts again on the 1st,
/// and is kept beside <c>sync.db</c> so a restart does not reset it.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class PoolAllowance
{
    /// <summary>The count's file name inside Zooid's data folder.</summary>
    public const string FileName = "zooid-pool-data.json";

    /// <summary>How many bytes may be counted between writes of the file.</summary>
    public const long SaveEvery = 64L * 1024 * 1024;

    private readonly object _lock = new();
    private readonly IPluginConfigurationManager _config;
    private readonly JsonFileStore<PoolMonth> _file;
    private readonly TimeProvider _time;
    private PoolMonth? _current;
    private long _unsaved;

    /// <summary>
    /// Initializes a new instance of the <see cref="PoolAllowance"/> class.
    /// </summary>
    /// <param name="paths">Gives Jellyfin's data folder.</param>
    /// <param name="config">Reads Monthly data.</param>
    /// <param name="time">The clock, which says when a month ends.</param>
    /// <param name="logger">Writes log entries.</param>
    public PoolAllowance(IApplicationPaths paths, IPluginConfigurationManager config, TimeProvider time, ILogger<PoolAllowance> logger)
        : this(Path.Combine((paths ?? throw new ArgumentNullException(nameof(paths))).DataPath, "zooid", FileName), config, time, logger)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="PoolAllowance"/> class at a given file.
    /// </summary>
    /// <param name="path">The count's file.</param>
    /// <param name="config">Reads Monthly data.</param>
    /// <param name="time">The clock, which says when a month ends.</param>
    /// <param name="logger">Writes log entries.</param>
    public PoolAllowance(string path, IPluginConfigurationManager config, TimeProvider time, ILogger<PoolAllowance> logger)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _config = config;
        _file = new JsonFileStore<PoolMonth>(path, logger);
        _time = time;
    }

    /// <summary>Gets the most this month may move, in bytes, or 0 for no limit.</summary>
    public long LimitBytes => Math.Max(0, _config.Configuration.MonthlyDataGb) * ByteSize.Gigabyte;

    /// <summary>
    /// Gets what this month has moved so far.
    /// </summary>
    /// <returns>The bytes.</returns>
    public long UsedBytes()
    {
        lock (_lock)
        {
            return This().Bytes;
        }
    }

    /// <summary>
    /// Gets whether this month has reached Monthly data.
    /// </summary>
    /// <returns><c>true</c> when no more may move until the 1st.</returns>
    public bool Reached()
    {
        var limit = LimitBytes;
        return limit > 0 && UsedBytes() >= limit;
    }

    /// <summary>
    /// Counts bytes that moved, and says whether they fit. Bytes that pass the limit are still counted, since they already moved.
    /// </summary>
    /// <param name="bytes">The bytes moved.</param>
    /// <returns><c>true</c> while this month is within Monthly data.</returns>
    public bool Take(int bytes)
    {
        var limit = LimitBytes;
        lock (_lock)
        {
            var month = This();
            month.Bytes += Math.Max(0, bytes);
            _unsaved += Math.Max(0, bytes);
            if (_unsaved >= SaveEvery)
            {
                Flush();
            }

            return limit <= 0 || month.Bytes <= limit;
        }
    }

    /// <summary>Writes the count now, as at the end of a run.</summary>
    public void Flush()
    {
        lock (_lock)
        {
            _file.Save(This());
            _unsaved = 0;
        }
    }

    /// <summary>The count for the month the clock is in, started again when a new month began.</summary>
    private PoolMonth This()
    {
        var name = _time.GetUtcNow().ToString("yyyy-MM", CultureInfo.InvariantCulture);
        _current ??= _file.Load();
        if (!string.Equals(_current.Name, name, StringComparison.Ordinal))
        {
            _current = new PoolMonth { Name = name };
            _file.Save(_current);
            _unsaved = 0;
        }

        return _current;
    }
}
