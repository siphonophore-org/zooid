using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.Zooid.Services.Connections;

/// <summary>
/// Picks which of a server's addresses to call: the last one that worked, with Server URL first otherwise.
/// A URL that fails is passed over for a minute. A background probe moves calls back to Server URL once it answers.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class UrlChooser
{
    /// <summary>How long a URL that failed is passed over.</summary>
    public static readonly TimeSpan PassOver = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<string, string> _working = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _failed = new(StringComparer.Ordinal);
    private readonly TimeProvider _time;

    /// <summary>
    /// Initializes a new instance of the <see cref="UrlChooser"/> class.
    /// </summary>
    /// <param name="time">The clock.</param>
    public UrlChooser(TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(time);
        _time = time;
    }

    /// <summary>
    /// Lists every address of a server with whether it may be private, Server URL first.
    /// </summary>
    /// <param name="server">The server's entry.</param>
    /// <returns>The addresses in their set order.</returns>
    public static IReadOnlyList<(string Url, bool AllowPrivate)> All(SourceServer server)
    {
        ArgumentNullException.ThrowIfNull(server);
        var all = new List<(string, bool)> { (server.Url.TrimEnd('/'), server.AllowPrivateNetwork) };
        all.AddRange(server.AlternativeUrls.Where(a => !string.IsNullOrWhiteSpace(a.Url)).Select(a => (a.Url.TrimEnd('/'), a.AllowPrivateNetwork)));
        return all.Where(u => u.Item1.Length > 0).Distinct().ToList();
    }

    /// <summary>
    /// Orders a server's addresses for one call: the last that worked, then the rest in order, with recent failures last.
    /// </summary>
    /// <param name="server">The server's entry.</param>
    /// <returns>The addresses to try, in order.</returns>
    public IReadOnlyList<(string Url, bool AllowPrivate)> Order(SourceServer server)
    {
        var all = All(server);
        var now = _time.GetUtcNow();
        var working = _working.GetValueOrDefault(Key(server));
        return all
            .OrderBy(u => _failed.TryGetValue(u.Url, out var at) && now - at < PassOver)
            .ThenByDescending(u => string.Equals(u.Url, working, StringComparison.Ordinal))
            .ThenBy(u => all.ToList().IndexOf(u))
            .ToList();
    }

    /// <summary>
    /// Notes that a call to an address worked.
    /// </summary>
    /// <param name="server">The server's entry.</param>
    /// <param name="url">The address.</param>
    public void Worked(SourceServer server, string url)
    {
        ArgumentNullException.ThrowIfNull(server);
        _working[Key(server)] = url;
        _failed.TryRemove(url, out _);
    }

    /// <summary>
    /// Notes that a call to an address failed to connect or timed out.
    /// </summary>
    /// <param name="url">The address.</param>
    public void Failed(string url) => _failed[url] = _time.GetUtcNow();

    /// <summary>
    /// Checks whether a failed call may move on to the next address without sending a request twice.
    /// </summary>
    /// <param name="method">The request's method.</param>
    /// <param name="connected">Whether the connection was made before the failure.</param>
    /// <param name="idempotent">Whether the route is safe to send twice.</param>
    /// <returns><c>true</c> when the call may move on.</returns>
    public static bool MayMoveOn(HttpMethod method, bool connected, bool idempotent)
    {
        ArgumentNullException.ThrowIfNull(method);
        return !connected || idempotent || method == HttpMethod.Get || method == HttpMethod.Head;
    }

    private static string Key(SourceServer server) => server.PeerId.Length > 0 ? server.PeerId : server.Key;
}
