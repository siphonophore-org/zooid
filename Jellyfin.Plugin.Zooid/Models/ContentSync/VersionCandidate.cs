using System;

namespace Jellyfin.Plugin.Zooid.Models.ContentSync;

/// <summary>
/// One version of a title, either held here or offered by a connection.
/// </summary>
/// <param name="FileId">The version's File ID.</param>
/// <param name="Size">Its size in bytes.</param>
/// <param name="Quality">Its picture and sound.</param>
/// <param name="AddedAtOriginUtc">When it was first added on the server it came from first.</param>
/// <param name="OriginRank">The rank of that server among this server's connections, 0 the highest, or <see cref="int.MaxValue"/> when not connected.</param>
/// <param name="Held">Whether this server holds it.</param>
/// <param name="HeldSinceUtc">When this server took it, when held.</param>
/// <param name="Playing">Whether it is playing now, so it is never replaced.</param>
public sealed record VersionCandidate(
    string FileId,
    long Size,
    MediaQuality Quality,
    DateTime AddedAtOriginUtc,
    int OriginRank,
    bool Held,
    DateTime? HeldSinceUtc,
    bool Playing);
