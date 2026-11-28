namespace Jellyfin.Plugin.Zooid.Models.Connections;

/// <summary>
/// One connection on the Connections page.
/// </summary>
/// <param name="ServerId">The other server's ID.</param>
/// <param name="Fingerprint">Its fingerprint.</param>
/// <param name="Name">Its name here.</param>
/// <param name="Role">Its role.</param>
/// <param name="Url">The address in use.</param>
/// <param name="Direction">Pull, Push, or Sync.</param>
/// <param name="Enabled">Whether it is on.</param>
/// <param name="IsManager">Whether it manages this server.</param>
public sealed record ConnectionRow(string ServerId, string Fingerprint, string Name, string Role, string Url, string Direction, bool Enabled, bool IsManager);
