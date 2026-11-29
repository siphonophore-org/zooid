using MediaBrowser.Controller.Configuration;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Utilities;

/// <summary>
/// The plugin's strings for text the server writes for everyone, such as activity log entries and the scheduled tasks'
/// names, in the server's display language. Read each time, so a change in the dashboard applies at once.
/// </summary>
public static class ServerWording
{
    private static IServerConfigurationManager? _config;

    /// <summary>Gets the server's display language, or US English until the plugin starts.</summary>
    public static string Language => _config?.Configuration is null ? StolonTranslations.FallbackLanguage : StolonTranslations.ServerLanguage(_config);

    /// <summary>Points the wording at the server's settings, as the plugin starts.</summary>
    /// <param name="config">The server configuration.</param>
    public static void Use(IServerConfigurationManager config) => _config = config;

    /// <summary>Gets a string in the server's display language.</summary>
    /// <param name="key">The string's key, from <see cref="TranslationKeys"/>.</param>
    /// <returns>The string.</returns>
    public static string Get(string key) => StolonTranslations.Get(key, Language);

    /// <summary>Gets a string in the server's display language with its placeholders filled.</summary>
    /// <param name="key">The string's key, from <see cref="TranslationKeys"/>.</param>
    /// <param name="args">The values for {0}, {1} and on.</param>
    /// <returns>The filled string.</returns>
    public static string Format(string key, params object?[] args) => StolonTranslations.Format(key, Language, args);
}
