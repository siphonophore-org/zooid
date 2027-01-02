using Jellyfin.Plugin.Zooid.Models.Peer;
using Jellyfin.Plugin.Zooid.Models.Sources;
using Jellyfin.Plugin.Zooid.Services.Links;

namespace Jellyfin.Plugin.Zooid.Models.Links;

/// <summary>What one server would stream for a link whose user wants it converted.</summary>
/// <param name="Option">The server as the engine reads it.</param>
/// <param name="Route">Where it streams from.</param>
/// <param name="Copy">The converted copy it holds, or null when it streams the original or converts it.</param>
public sealed record LinkOffer(SourceOption Option, LinkRoute Route, LinkCopyOffer? Copy);
