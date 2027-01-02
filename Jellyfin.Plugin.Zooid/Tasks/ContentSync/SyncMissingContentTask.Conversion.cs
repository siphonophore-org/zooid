using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Configuration;
using Jellyfin.Plugin.Zooid.Models.Common;
using Jellyfin.Plugin.Zooid.Models.ContentSync;
using Jellyfin.Plugin.Zooid.Models.Conversion;
using Jellyfin.Plugin.Zooid.Models.Peer;
using Jellyfin.Plugin.Zooid.Models.Sources;
using Jellyfin.Plugin.Zooid.Services.ContentSync.Downloads;
using Jellyfin.Plugin.Zooid.Services.Conversion;
using Jellyfin.Plugin.Zooid.Services.Links;
using Jellyfin.Plugin.Zooid.Services.Sources;
using Jellyfin.Plugin.Zooid.Services.ContentSync;
using Jellyfin.Plugin.Zooid.Tasks.Common;
using Jellyfin.Plugin.Zooid.Utilities;
using Microsoft.Extensions.Logging;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Tasks.ContentSync;

/// <summary>The download step's side of converted copies: asking the source, and moving a row between its original and its converted file.</summary>
public partial class SyncMissingContentTask
{
    /// <summary>
    /// Finds the converted file a row takes in place of its original, from whichever server the <see cref="SourceDecisionEngine"/> puts first.
    /// Only files made from the exact original the row follows count, so a converted copy never passes for another version of it.
    /// </summary>
    /// <param name="record">The row about to be downloaded.</param>
    /// <param name="source">The server the row follows, which has the original.</param>
    /// <param name="others">The other servers this one copies from.</param>
    /// <param name="cancellationToken">Cancels the questions.</param>
    /// <returns>The converted file, or null to take the original.</returns>
    /// <exception cref="ApplyWaitingException">A server is still converting the file.</exception>
    /// <exception cref="ReasonException">No server could convert the file.</exception>
    private async Task<ChosenFile?> ChooseConvertedAsync(SyncItem record, ScanSource source, IReadOnlyList<ScanSource> others, CancellationToken cancellationToken)
    {
        // A copy kept from a link stands in for the original, so it is always the original.
        var wish = ConversionProfiles.WishOf(ConfigManager.Configuration);
        var format = ConversionProfiles.FormatText(wish, LinkPaths.IsSong(record.SourcePath));
        if (record.StorageMode != StorageMode.Copy || record.Kept is KeptReason.Pick or KeptReason.Hand || wish is null || format is null
            || !Guid.TryParse(record.SourceItemId, out var itemId) || FileValidationService.ShouldSkipDownload(record, 0, out _))
        {
            return null;
        }

        // A copy the source was itself given converted is passed on as it is.
        var held = await source.Client.CopyAtAsync(record.SourcePath, cancellationToken).ConfigureAwait(false);
        if (held?.Converted == true)
        {
            return null;
        }

        var origin = string.IsNullOrEmpty(held?.OriginServerId) ? source.Server.PeerId : held.OriginServerId;
        var found = new Dictionary<SourceOption, (ScanSource Source, Guid ItemId, PeerCopy? Copy)>(ReferenceEqualityComparer.Instance);
        var converts = await source.Client.ConvertsAsync(cancellationToken).ConfigureAwait(false);
        found[OptionOf(source, converts ? SourceFile.Convertible : SourceFile.Original, record.SourceSize, true)] = (source, itemId, null);
        foreach (var other in others)
        {
            if (await HeldByAsync(record, other, origin, format, cancellationToken).ConfigureAwait(false) is { } option)
            {
                found[OptionOf(other, option.File, option.Copy.Size, false)] = (other, Guid.Parse(option.Copy.ItemId!), option.Copy);
            }
        }

        var fallback = ConfigManager.Configuration.ConversionFallback;
        if (fallback == SourceFallback.Closest && found.Count > 1 && found.Keys.All(o => o.File is SourceFile.Original or SourceFile.OtherCopy))
        {
            // Nothing is in the wanted format, so what is inside each file decides.
            foreach (var option in found.Keys.ToList())
            {
                found.Remove(option, out var file);
                found[option with { Misses = await MissesOfAsync(file.Source, file.ItemId, wish, cancellationToken).ConfigureAwait(false) }] = file;
            }
        }

        var order = SourceDecisionEngine.Order(found.Keys, new SourceNeed(false, true, fallback)).ToList();

        // A server already converting the file keeps the job, however busy it looks by now.
        if (_asks?.ServerFor(record.SourceItemId) is { } asked
            && order.Find(o => o.File == SourceFile.Convertible && string.Equals(found[o].Source.Server.Key, asked, StringComparison.OrdinalIgnoreCase)) is { } working)
        {
            order.Remove(working);
            order.Insert(order.TakeWhile(o => o.File == SourceFile.MatchingCopy).Count(), working);
        }

        ReasonException? failure = null;
        foreach (var option in order)
        {
            var (giver, id, copy) = found[option];
            switch (option.File)
            {
                case SourceFile.MatchingCopy or SourceFile.OtherCopy when failure is null || option.File == SourceFile.MatchingCopy:
                    if (await FreeNameAsync(record, Path.GetExtension(copy!.Path), null).ConfigureAwait(false))
                    {
                        Logger.LogDebug("Takes the converted copy of {Path} that '{Server}' keeps", FormatUtilities.SanitizeForLog(record.SourcePath), giver.Name);
                        return new ChosenFile(giver, id, null, copy.Size, Path.GetExtension(copy.Path), copy.Conversion!);
                    }

                    continue;
                case SourceFile.Convertible:
                    try
                    {
                        if (await AskConvertedAsync(record, giver, id, wish, format, cancellationToken).ConfigureAwait(false) is { } made)
                        {
                            return made;
                        }

                        // The original fits as it is, or its name is taken.
                        return null;
                    }
                    // A server that is still converting keeps the job, so no other one is asked.
                    catch (ReasonException ex) when (ex is not ApplyWaitingException)
                    {
                        _asks?.Forget(record.SourceItemId);
                        failure ??= ex;
                        continue;
                    }
                    catch (System.Net.Http.HttpRequestException ex) when (!ReferenceEquals(giver, source))
                    {
                        _asks?.Forget(record.SourceItemId);
                        Logger.LogDebug(ex, "'{Server}' could not be asked to convert {Path}, so another server is", giver.Name, FormatUtilities.SanitizeForLog(record.SourcePath));
                        continue;
                    }

                default:
                    return failure is null ? null : throw failure;
            }
        }

        return failure is null ? null : throw failure;
    }

    /// <summary>Counts how many parts of a server's file are outside the wanted format. A file the server does not describe counts as the furthest.</summary>
    private async Task<int> MissesOfAsync(ScanSource source, Guid itemId, ConversionWish wish, CancellationToken cancellationToken)
    {
        try
        {
            return ConversionPlanner.Misses(ConversionSource.Of(await source.Client.FindItemDetailsAsync(itemId, cancellationToken).ConfigureAwait(false)), wish);
        }
        catch (System.Net.Http.HttpRequestException ex)
        {
            Logger.LogDebug(ex, "'{Server}' did not say what is inside item {ItemId}", source.Name, itemId);
            return int.MaxValue;
        }
    }

    /// <summary>Describes what a server can give as the engine reads it.</summary>
    private SourceOption OptionOf(ScanSource source, SourceFile file, long size, bool own)
        => new(source.Server.PeerId, source.Client.PeerRating, ConfigManager.Configuration.Servers.IndexOf(source.Server), own, Load: source.Client.PeerLoad?.Total ?? 0, File: file, Size: size);

    /// <summary>
    /// Says what another server holds of a row's original: a copy converted from it, or the original itself when that server converts.
    /// The copy must come from the same origin and from an original of the same size, so one made before the original changed is passed over.
    /// </summary>
    private async Task<(SourceFile File, PeerCopy Copy)?> HeldByAsync(SyncItem record, ScanSource other, string origin, string format, CancellationToken cancellationToken)
    {
        var here = LinkPaths.CopiedPathOf(record);
        if (record.SourceSize <= 0 || string.IsNullOrEmpty(here) || string.IsNullOrEmpty(origin))
        {
            return null;
        }

        try
        {
            foreach (var path in other.Server.GetEnabledLibraryMappings().SelectMany(m => MappingPaths.SourcePathsFor(m, here)))
            {
                if (await other.Client.CopyOfAsync(path, cancellationToken).ConfigureAwait(false) is not { } copy
                    || !string.Equals(copy.OriginServerId, origin, StringComparison.OrdinalIgnoreCase) || !Guid.TryParse(copy.ItemId, out _))
                {
                    continue;
                }

                if (!copy.Converted)
                {
                    return copy.Size == record.SourceSize && await other.Client.ConvertsAsync(cancellationToken).ConfigureAwait(false) ? (SourceFile.Convertible, copy) : null;
                }

                return copy.Conversion is { IsValid: true } made && made.OriginalSize == record.SourceSize && copy.Size > 0 && IsConvertedExtension(record, Path.GetExtension(copy.Path))
                    ? (string.Equals(made.Format, format, StringComparison.Ordinal) ? SourceFile.MatchingCopy : SourceFile.OtherCopy, copy)
                    : null;
            }
        }
        // Another server is only ever a better place to take the file from, so one that does not answer is passed over.
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or IOException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            Logger.LogDebug(ex, "Could not ask '{Server}' what it holds of {Path}", other.Name, FormatUtilities.SanitizeForLog(record.SourcePath));
        }

        return null;
    }

    /// <summary>Asks a server that has the original to convert it.</summary>
    /// <returns>The converted file that is ready, or null to take the original.</returns>
    private async Task<ChosenFile?> AskConvertedAsync(SyncItem record, ScanSource giver, Guid itemId, ConversionWish wish, string format, CancellationToken cancellationToken)
    {
        var answer = await giver.Client.AskConvertedAsync(itemId, wish, cancellationToken).ConfigureAwait(false);
        switch (answer.State)
        {
            case ConversionState.Queued:
            case ConversionState.Working:
                _asks?.Keep(record.SourceItemId, giver.Server.Key);
                throw new ApplyWaitingException(TranslationKeys.RowConverting, giver.Name);
            case ConversionState.Failed:
                throw new ReasonException(TranslationKeys.RowConversionFailed, giver.Name, answer.Reason ?? ReasonText.Of(TranslationKeys.ReasonNoDetail));
            case ConversionState.Ready when answer.Size > 0 && !string.IsNullOrEmpty(answer.Id) && IsConvertedExtension(record, answer.Extension):
                break;
            default:
                return null;
        }

        // The listed size is what the next scan compares, even when the library there is behind.
        return await FreeNameAsync(record, answer.Extension!, () => giver.Client.ReleaseConvertedAsync(itemId, answer.Id, cancellationToken)).ConfigureAwait(false)
            ? new ChosenFile(giver, itemId, answer.Id, answer.Size, answer.Extension!, new ConversionRecord(record.SourceSize > 0 ? record.SourceSize : answer.SourceSize, format))
            : null;
    }

    /// <summary>Says whether the name a converted file would get here is free, and lets the file go when it is not.</summary>
    private async Task<bool> FreeNameAsync(SyncItem record, string extension, Func<Task>? release)
    {
        var target = LinkPaths.StemOf(record.LocalPath!) + extension;
        if (TypedManager.GetOtherByLocalPath(target, record.SourceItemId) is null
            && (string.Equals(target, record.LocalPath, StringComparison.Ordinal) || !File.Exists(target)))
        {
            return true;
        }

        Logger.LogInformation("Takes the original of {Path}, since another file already has the name its converted copy would get", FormatUtilities.SanitizeForLog(record.LocalPath));
        if (release is not null)
        {
            await release().ConfigureAwait(false);
        }

        return false;
    }

    /// <summary>
    /// Connects the other servers this one copies from, for a row applied outside a run. A run has them connected already.
    /// </summary>
    /// <param name="source">The server the row follows.</param>
    /// <param name="opened">Gets what was connected here, which the caller disposes.</param>
    /// <returns>The servers.</returns>
    private List<ScanSource> OthersThan(ScanSource source, List<ScanSource> opened)
    {
        var others = new List<ScanSource>();
        if (ConversionProfiles.WishOf(ConfigManager.Configuration) is null)
        {
            return others;
        }

        foreach (var server in ConfigManager.Configuration.GetPullServers().Where(s => s.Takes(Models.Queue.HintKind.Content) && !string.Equals(s.Key, source.Server.Key, StringComparison.OrdinalIgnoreCase)))
        {
            if (Sources.FirstOrDefault(s => string.Equals(s.Server.Key, server.Key, StringComparison.OrdinalIgnoreCase)) is { } connected)
            {
                others.Add(connected);
            }
            else if (AppliesOneRow && _clients is not null)
            {
                var fresh = new ScanSource(server, _clients.Create(server), ConfigManager.Configuration.Servers.IndexOf(server));
                opened.Add(fresh);
                others.Add(fresh);
            }
        }

        return others;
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
    private static Action PointAt(SyncItem record, ChosenFile? converted)
    {
        var (path, size, from, made) = (record.LocalPath, record.ConvertedSize, record.ConvertedFrom, record.Conversion);
        if (converted is not null)
        {
            record.LocalPath = LinkPaths.StemOf(path!) + converted.Extension;
            record.ConvertedSize = converted.Size;
            record.ConvertedFrom = converted.Made.OriginalSize;
            record.Conversion = converted.Made;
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
            record.Conversion = made;
        };
    }

    /// <summary>
    /// Settles a row whose file arrived: the source may delete the converted file it kept, and the row's earlier file under another extension is removed.
    /// </summary>
    private async Task SettleArrivedAsync(SyncItem record, ChosenFile? converted, string? earlier, CancellationToken cancellationToken)
    {
        _asks?.Forget(record.SourceItemId);
        if (converted?.ConversionId is { } done)
        {
            await converted.Source.Client.ReleaseConvertedAsync(converted.ItemId, done, cancellationToken).ConfigureAwait(false);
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
