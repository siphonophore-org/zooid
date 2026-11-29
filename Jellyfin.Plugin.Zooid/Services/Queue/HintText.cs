using Jellyfin.Plugin.Zooid.Models.Queue;
using Jellyfin.Plugin.Zooid.Utilities;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.Queue;

/// <summary>
/// The words a hint's reason uses for a sync type, kept so each reader sees them in their own language.
/// </summary>
public static class HintText
{
    /// <summary>Names a sync type as kept text.</summary>
    /// <param name="kind">The sync type.</param>
    /// <returns>The kept text of its name, or its plain name for a kind this build does not know.</returns>
    public static string Kind(HintKind kind) => kind switch
    {
        HintKind.Content => ReasonText.Of(TranslationKeys.SyncTypeContent),
        HintKind.Metadata => ReasonText.Of(TranslationKeys.LabelMetadata),
        HintKind.People => ReasonText.Of(TranslationKeys.People),
        _ => kind.ToString()
    };
}
