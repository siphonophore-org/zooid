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
/// <param name="ManagedHere">Whether it names this server as its manager.</param>
/// <param name="LastCallerAddress">The address it last made a signed call from since this server started, or an empty string.</param>
/// <param name="LastCalledUnix">When it made that call, in Unix seconds, or 0.</param>
/// <param name="LastCallRefused">Whether the address lock refused that call.</param>
public sealed record ConnectionRow(string ServerId, string Fingerprint, string Name, string Role, string Url, string Direction, bool Enabled, bool IsManager, bool ManagedHere, string LastCallerAddress, long LastCalledUnix, bool LastCallRefused);
