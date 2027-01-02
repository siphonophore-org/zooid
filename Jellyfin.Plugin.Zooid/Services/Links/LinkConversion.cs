using System;
using Jellyfin.Plugin.Zooid.Models.Conversion;

namespace Jellyfin.Plugin.Zooid.Services.Links;

/// <summary>A link that plays as a converted stream for one user here.</summary>
/// <param name="Id">The ID of the media source Jellyfin plays it from.</param>
/// <param name="Link">The link.</param>
/// <param name="ItemId">The item the user plays.</param>
/// <param name="VersionId">The version of the item the link is.</param>
/// <param name="UserId">The user.</param>
/// <param name="Route">The server that converts it.</param>
/// <param name="Stream">The stream that server opened, or the tracks of the copy it holds.</param>
/// <param name="Copy">The converted copy streamed as a file, or null when the server converts while it plays.</param>
public sealed record LinkConversion(string Id, LinkEntry Link, Guid ItemId, Guid VersionId, Guid UserId, LinkRoute Route, ConvertedStreamAnswer Stream, LinkEntry? Copy = null);
