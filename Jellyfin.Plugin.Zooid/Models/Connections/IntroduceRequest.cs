namespace Jellyfin.Plugin.Zooid.Models.Connections;

/// <summary>
/// The Connections page introducing one connection to another.
/// </summary>
/// <param name="ServerId">The connection to introduce.</param>
/// <param name="ToServerId">The connection to introduce it to.</param>
public sealed record IntroduceRequest(string ServerId, string ToServerId);
