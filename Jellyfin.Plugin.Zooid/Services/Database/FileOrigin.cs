using System;

namespace Jellyfin.Plugin.Zooid.Services.Database;

/// <summary>
/// Where one local file came from.
/// </summary>
/// <param name="LocalPath">The file's path here.</param>
/// <param name="FileId">Its File ID, worked out here from its bytes.</param>
/// <param name="CameFrom">The server ID of the connection it came through.</param>
/// <param name="OriginServerId">The server ID it was first added on.</param>
/// <param name="AddedAtOrigin">When it was first added there, or null when unknown.</param>
/// <param name="HeldSince">When this server took it.</param>
public sealed record FileOrigin(string LocalPath, string FileId, string CameFrom, string OriginServerId, DateTime? AddedAtOrigin, DateTime HeldSince);
