using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.Common;
using Jellyfin.Plugin.Zooid.Models.ContentSync;
using Jellyfin.Plugin.Zooid.Models.Conversion;
using Jellyfin.Plugin.Zooid.Services.ContentSync.Downloads;
using Jellyfin.Plugin.Zooid.Services.Conversion;
using Jellyfin.Plugin.Zooid.Services.Links;
using Jellyfin.Plugin.Zooid.Tasks.Common;
using Jellyfin.Plugin.Zooid.Utilities;
using Microsoft.Extensions.Logging;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Tasks.ContentSync;

/// <summary>The download step's side of converted copies: asking the source, and moving a row between its original and its converted file.</summary>
public partial class SyncMissingContentTask
{
    /// <summary>
    /// Asks the source for the row's file in the format this server wants.
    /// </summary>
    /// <param name="record">The row about to be downloaded.</param>
    /// <param name="source">The server it comes from.</param>
    /// <param name="cancellationToken">Cancels the question.</param>
    /// <returns>The converted file that is ready, or null to take the original.</returns>
    /// <exception cref="ApplyWaitingException">The source is still converting the file.</exception>
    /// <exception cref="ReasonException">The source could not convert the file.</exception>
    private async Task<ConversionAnswer?> AskConvertedAsync(SyncItem record, ScanSource source, CancellationToken cancellationToken)
    {
        // A copy kept from a link stands in for the original, so it is always the original.
        if (record.StorageMode != StorageMode.Copy || record.Kept is KeptReason.Pick or KeptReason.Hand
            || ConversionProfiles.WishOf(ConfigManager.Configuration) is not { } wish
            || !Guid.TryParse(record.SourceItemId, out var itemId)
            || FileValidationService.ShouldSkipDownload(record, 0, out _)
            || !await source.Client.ConvertsAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        // A copy the source was itself given converted is passed on as it is.
        if ((await source.Client.CopyAtAsync(record.SourcePath, cancellationToken).ConfigureAwait(false))?.Converted == true)
        {
            return null;
        }

        var answer = await source.Client.AskConvertedAsync(itemId, wish, cancellationToken).ConfigureAwait(false);
        switch (answer.State)
        {
            case ConversionState.Queued:
            case ConversionState.Working:
                throw new ApplyWaitingException(TranslationKeys.RowConverting, source.Name);
            case ConversionState.Failed:
                throw new ReasonException(TranslationKeys.RowConversionFailed, source.Name, answer.Reason ?? ReasonText.Of(TranslationKeys.ReasonNoDetail));
            case ConversionState.Ready when answer.Size > 0 && !string.IsNullOrEmpty(answer.Id) && IsConvertedExtension(record, answer.Extension):
                break;
            default:
                return null;
        }

        var target = LinkPaths.StemOf(record.LocalPath!) + answer.Extension;
        if (TypedManager.GetOtherByLocalPath(target, record.SourceItemId) is null
            && (string.Equals(target, record.LocalPath, StringComparison.Ordinal) || !File.Exists(target)))
        {
            return answer;
        }

        Logger.LogInformation("Takes the original of {Path}, since another file already has the name its converted copy would get", FormatUtilities.SanitizeForLog(record.LocalPath));
        await source.Client.ReleaseConvertedAsync(itemId, answer.Id, cancellationToken).ConfigureAwait(false);
        return null;
    }

    /// <summary>Says whether an extension is one a converted copy of the row's kind can have, since it comes from another server and becomes part of a path.</summary>
    private static bool IsConvertedExtension(SyncItem record, string? extension)
        => extension is not null && System.Linq.Enumerable.Contains(
            LinkPaths.IsSong(record.SourcePath) ? ConversionProfiles.MusicExtensions : ConversionProfiles.VideoExtensions,
            extension,
            StringComparer.Ordinal);

    /// <summary>
    /// Points a row at the file it is about to get, and returns what puts it back when the download fails.
    /// </summary>
    /// <param name="record">The row.</param>
    /// <param name="converted">The converted file, or null for the original.</param>
    /// <returns>An action that restores the row.</returns>
    private static Action PointAt(SyncItem record, ConversionAnswer? converted)
    {
        var (path, size, from) = (record.LocalPath, record.ConvertedSize, record.ConvertedFrom);
        if (converted is not null)
        {
            record.LocalPath = LinkPaths.StemOf(path!) + converted.Extension;
            record.ConvertedSize = converted.Size;

            // The listed size is what the next scan compares, even when the library there is behind.
            record.ConvertedFrom = record.SourceSize > 0 ? record.SourceSize : converted.SourceSize;
        }
        else if (record.IsConverted)
        {
            record.LocalPath = LinkPaths.CopiedPathOf(record) ?? path;
            record.ClearConversion();
        }

        return () =>
        {
            record.LocalPath = path;
            record.ConvertedSize = size;
            record.ConvertedFrom = from;
        };
    }

    /// <summary>
    /// Settles a row whose file arrived: the source may delete the converted file it kept, and the row's earlier file under another extension is removed.
    /// </summary>
    private async Task SettleArrivedAsync(SyncItem record, ScanSource source, ConversionAnswer? converted, string? earlier, CancellationToken cancellationToken)
    {
        if (converted is not null)
        {
            await source.Client.ReleaseConvertedAsync(Guid.Parse(record.SourceItemId), converted.Id!, cancellationToken).ConfigureAwait(false);
        }

        if (string.IsNullOrEmpty(earlier) || string.Equals(earlier, record.LocalPath, StringComparison.Ordinal))
        {
            return;
        }

        record.LocalItemId = null;
        if (File.Exists(earlier) && TypedManager.GetOtherByLocalPath(earlier, record.SourceItemId) is null)
        {
            _downloadService.RemoveReplaced(earlier, ConfigManager.Configuration);
            _changedFiles.Enqueue(earlier);
            Logger.LogDebug("Replaced {Old} with {New}", FormatUtilities.SanitizeForLog(Path.GetFileName(earlier)), FormatUtilities.SanitizeForLog(Path.GetFileName(record.LocalPath)));
        }
    }
}
