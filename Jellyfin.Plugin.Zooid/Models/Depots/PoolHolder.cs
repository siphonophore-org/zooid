using Jellyfin.Plugin.Zooid.Models.Configuration;

namespace Jellyfin.Plugin.Zooid.Models.Depots;

/// <summary>
/// A connection that holds a file in its pool cache.
/// </summary>
/// <param name="Server">The holder's server entry.</param>
/// <param name="FileId">The File ID it holds.</param>
/// <param name="Rating">How it rates this server as a reader.</param>
public sealed record PoolHolder(SourceServer Server, string FileId, ReaderRating Rating);
