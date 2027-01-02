using System;
using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.Conversion;

/// <summary>
/// Remembers which server converts each file this one waits for. Asking makes that server busier, so without this the next question would go
/// to another one, and every server in the pool would convert the same file.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class ConversionAsks
{
    private readonly ConcurrentDictionary<string, string> _asked = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Gets the server that converts a row's file.</summary>
    /// <param name="sourceItemId">The row's item.</param>
    /// <returns>The server's key, or null while none was asked.</returns>
    public string? ServerFor(string sourceItemId) => _asked.TryGetValue(sourceItemId, out var key) ? key : null;

    /// <summary>Keeps a row with the server that converts its file.</summary>
    /// <param name="sourceItemId">The row's item.</param>
    /// <param name="serverKey">The server's key.</param>
    public void Keep(string sourceItemId, string serverKey) => _asked[sourceItemId] = serverKey;

    /// <summary>Forgets a row whose file arrived, or whose server could not convert it.</summary>
    /// <param name="sourceItemId">The row's item.</param>
    public void Forget(string sourceItemId) => _asked.TryRemove(sourceItemId, out _);
}
