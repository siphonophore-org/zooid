using Jellyfin.Plugin.Zooid.Models.Configuration;

namespace Jellyfin.Plugin.Zooid.Models.Sources;

/// <summary>A server that could give this one a file, and what it would give. Only files known to be the title's original or made from it are options.</summary>
/// <param name="ServerId">The server's ID.</param>
/// <param name="Rating">How that server rates this one as a reader.</param>
/// <param name="RankIndex">The server's place in this server's Connections list, 0 the top.</param>
/// <param name="IsOwnServer">Whether it is the server the file is followed on.</param>
/// <param name="Room">How many more streams it takes from this server, 0 when full, <see cref="long.MaxValue"/> for no limit.</param>
/// <param name="Load">How many streams and conversions it is busy with.</param>
/// <param name="File">What it can give.</param>
/// <param name="Size">The size of what it gives, 0 when unknown.</param>
/// <param name="TooSlow">Whether it sends less than the file needs to play.</param>
/// <param name="Misses">How many parts of what it gives are outside the wanted format. It counts only for <see cref="SourceFallback.Closest"/>.</param>
public sealed record SourceOption(
    string ServerId,
    ReaderRating Rating,
    int RankIndex,
    bool IsOwnServer,
    long Room = long.MaxValue,
    int Load = 0,
    SourceFile File = SourceFile.Original,
    long Size = 0,
    bool TooSlow = false,
    int Misses = 0);
