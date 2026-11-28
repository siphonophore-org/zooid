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
/// Picks which of a server's addresses to call: Server URL first, then each alternative URL in order.
/// A URL that fails is passed over for a minute, then tried again in its place, so calls go back to Server URL once it answers.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class UrlChooser
{
    /// <summary>How long a URL that failed is passed over.</summary>
    public static readonly TimeSpan PassOver = TimeSpan.FromMinutes(1);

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
    /// Orders a server's addresses for one call: in their set order, with recent failures last.
    /// </summary>
    /// <param name="server">The server's entry.</param>
    /// <returns>The addresses to try, in order.</returns>
    public IReadOnlyList<(string Url, bool AllowPrivate)> Order(SourceServer server)
    {
        var all = All(server);
        var now = _time.GetUtcNow();
        return all.OrderBy(u => _failed.TryGetValue(u.Url, out var at) && now - at < PassOver).ToList();
    }

    /// <summary>
    /// Notes that a call to an address worked.
    /// </summary>
    /// <param name="url">The address.</param>
    public void Worked(string url) => _failed.TryRemove(url, out _);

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
}
