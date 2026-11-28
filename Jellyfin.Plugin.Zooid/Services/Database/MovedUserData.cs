using System;

namespace Jellyfin.Plugin.Zooid.Services.Database;

/// <summary>
/// One user's watch state for a file whose title folder moved, waiting for the file to appear at its new path.
/// </summary>
/// <param name="LocalPath">The file's new path.</param>
/// <param name="UserId">The local user.</param>
/// <param name="Played">Whether the user played it.</param>
/// <param name="PositionTicks">Where the user stopped.</param>
/// <param name="PlayCount">How many times the user played it.</param>
/// <param name="LastPlayed">When the user last played it.</param>
/// <param name="Favorite">Whether it is the user's favorite.</param>
public sealed record MovedUserData(string LocalPath, Guid UserId, bool Played, long PositionTicks, int PlayCount, DateTime? LastPlayed, bool Favorite);
