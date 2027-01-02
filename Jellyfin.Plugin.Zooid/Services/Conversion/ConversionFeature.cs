using Jellyfin.Plugin.Zooid.Configuration;

namespace Jellyfin.Plugin.Zooid.Services.Conversion;

/// <summary>The <c>Convert</c> feature in a peer's capabilities: this server converts files for the servers that copy from it.</summary>
public static class ConversionFeature
{
    /// <summary>The name of the feature in a peer's capabilities.</summary>
    public const string Name = "Convert";

    /// <summary>Says whether this server converts files for others.</summary>
    /// <param name="config">The configuration to read.</param>
    /// <returns><c>true</c> when it does.</returns>
    public static bool Offered(PluginConfiguration config) => config?.ConvertDownloads == true;

    /// <summary>Says whether this server converts videos while others stream them.</summary>
    /// <param name="config">The configuration to read.</param>
    /// <returns><c>true</c> when it does.</returns>
    public static bool StreamsOffered(PluginConfiguration config) => Offered(config) && config.ConvertMaxStreams > 0;
}
