using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Services.ContentSync.Tables;
using Jellyfin.Plugin.Zooid.Services.Database;
using Jellyfin.Plugin.Zooid.Services.Queue;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Siphonophore.Stolon;
using Jellyfin.Plugin.Zooid.Utilities;

namespace Jellyfin.Plugin.Zooid.Services.ContentSync;

/// <summary>
/// Moves a whole title folder of a split library to another of its paths when it outgrows its own: copy, check, then delete.
/// Each user's watch state goes with it, and is put back when Jellyfin lists the files at their new path.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class FolderMover
{
    /// <summary>The suffix of a folder being copied, until it is whole.</summary>
    public const string MovingSuffix = ".zooid-moving";

    private readonly ILibraryManager _library;
    private readonly IUserManager _users;
    private readonly IUserDataManager _userData;
    private readonly ContentSyncTableManager _content;
    private readonly TitlePlacementStore _placements;
    private readonly MovedUserDataStore _moved;
    private readonly TimeProvider _time;
    private readonly ILogger<FolderMover> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="FolderMover"/> class.
    /// </summary>
    /// <param name="library">Finds the items in the folder.</param>
    /// <param name="users">Lists the users whose watch state moves.</param>
    /// <param name="userData">Reads each user's watch state.</param>
    /// <param name="content">Points the folder's rows at the new path.</param>
    /// <param name="placements">Records the folder's new path.</param>
    /// <param name="moved">Holds the watch state until the files appear again.</param>
    /// <param name="time">The clock.</param>
    /// <param name="logger">Writes log entries.</param>
    public FolderMover(ILibraryManager library, IUserManager users, IUserDataManager userData, ContentSyncTableManager content, TitlePlacementStore placements, MovedUserDataStore moved, TimeProvider time, ILogger<FolderMover> logger)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(userData);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(placements);
        ArgumentNullException.ThrowIfNull(moved);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _library = library;
        _users = users;
        _userData = userData;
        _content = content;
        _placements = placements;
        _moved = moved;
        _time = time;
        _logger = logger;
    }

    /// <summary>
    /// Moves a title folder to another path of its split.
    /// </summary>
    /// <param name="mappingKey">The mapping's placement key.</param>
    /// <param name="titleFolder">The title folder's name.</param>
    /// <param name="fromRoot">The path it is on.</param>
    /// <param name="toRoot">The path it moves to.</param>
    /// <param name="cancellationToken">Cancels the copy, which leaves the folder where it was.</param>
    /// <returns><c>true</c> when the folder is on the new path.</returns>
    public async Task<bool> MoveAsync(string mappingKey, string titleFolder, string fromRoot, string toRoot, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(titleFolder);
        var from = Path.Combine(fromRoot, titleFolder);
        var to = Path.Combine(toRoot, titleFolder);
        if (!Directory.Exists(from) || Directory.Exists(to))
        {
            return false;
        }

        var staging = to + MovingSuffix;
        try
        {
            await CopyAsync(from, staging, to, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            TryDelete(staging);
            _logger.LogWarning("Could not move {Title} to {Path}, so it stays where it was: {Reason}", FormatUtilities.SanitizeForLog(titleFolder), FormatUtilities.SanitizeForLog(toRoot), ex.Message);
            if (ex is OperationCanceledException)
            {
                throw;
            }

            return false;
        }

        KeepWatchState(from, to);
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            WrittenFiles.MarkRemoved(file);
        }

        Directory.Move(staging, to);
        TryDelete(from);
        _content.MoveLocalFolder(from, to);
        _placements.Set(mappingKey, titleFolder, toRoot, _time.GetUtcNow().UtcDateTime);
        _logger.LogInformation("Moved {Title} from {From} to {To}, since it no longer fit", FormatUtilities.SanitizeForLog(titleFolder), FormatUtilities.SanitizeForLog(fromRoot), FormatUtilities.SanitizeForLog(toRoot));
        return true;
    }

    /// <summary>
    /// Copies a folder whole, checking every file's size, and marks each file's final path as written by a sync.
    /// </summary>
    private static async Task CopyAsync(string from, string to, string final, CancellationToken cancellationToken)
    {
        foreach (var source in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var target = Path.Combine(to, Path.GetRelativePath(from, source));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            WrittenFiles.Mark(Path.Combine(final, Path.GetRelativePath(from, source)));
            var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan | FileOptions.Asynchronous);
            await using (input.ConfigureAwait(false))
            {
                var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, FileOptions.Asynchronous);
                await using (output.ConfigureAwait(false))
                {
                    await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
                }
            }

            if (new FileInfo(target).Length != new FileInfo(source).Length)
            {
                throw new ReasonIOException(TranslationKeys.MoveCopyWrongSize, null, Path.GetFileName(source));
            }
        }
    }

    /// <summary>
    /// Keeps each user's watch state for every file in the folder, under the path the file will have.
    /// </summary>
    private void KeepWatchState(string from, string to)
    {
        var users = _users.GetUsers().ToList();
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            if (_library.FindByPath(file, false) is not { } item)
            {
                continue;
            }

            var newPath = Path.Combine(to, Path.GetRelativePath(from, file));
            foreach (var user in users)
            {
                var data = _userData.GetUserData(user, item);
                if (data is null || (!data.Played && data.PlaybackPositionTicks == 0 && data.PlayCount == 0 && !data.IsFavorite))
                {
                    continue;
                }

                _moved.Add(new MovedUserData(newPath, user.Id, data.Played, data.PlaybackPositionTicks, data.PlayCount, data.LastPlayedDate, data.IsFavorite));
            }
        }
    }

    private void TryDelete(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Could not remove {Folder}: {Reason}", FormatUtilities.SanitizeForLog(folder), ex.Message);
        }
    }
}
