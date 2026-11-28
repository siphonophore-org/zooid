using Jellyfin.Plugin.Zooid.Models.Configuration;

namespace Jellyfin.Plugin.Zooid.Models.Links;

/// <summary>
/// A server that could serve a play: the link's own server, another that holds the same file, or a depot.
/// </summary>
/// <param name="ServerId">The server's ID.</param>
/// <param name="Rating">How that server rates this one as a reader.</param>
/// <param name="RankIndex">The server's place in this server's Connections list, 0 the top.</param>
/// <param name="IsOwnServer">Whether it is the server the link was written for.</param>
/// <param name="Room">How many more streams it takes from this server, 0 when full, <see cref="long.MaxValue"/> for no limit.</param>
/// <param name="OpenPlays">How many plays it serves now.</param>
/// <param name="BytesPerSecond">Its measured speed to this server, 0 when unknown.</param>
public sealed record StandInCandidate(
    string ServerId,
    ReaderRating Rating,
    int RankIndex,
    bool IsOwnServer,
    long Room,
    int OpenPlays,
    long BytesPerSecond);
