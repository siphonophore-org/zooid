namespace Jellyfin.Plugin.Zooid.Services.Links;

/// <summary>
/// A route to a holder: a connection that keeps the link's file in its pool cache and serves it by File ID.
/// Each piece it sends is checked against the link's own server's piece list.
/// </summary>
/// <param name="ServerKey">The key of the holder's server entry.</param>
/// <param name="ItemId">The link's own server's id of the file, which playback is reported under.</param>
/// <param name="FileId">The File ID the holder keeps.</param>
public sealed record HolderRoute(string ServerKey, string ItemId, string FileId) : LinkRoute(ServerKey, ItemId);
