namespace Jellyfin.Plugin.Zooid.Services.Connections;

/// <summary>
/// The address a connection last made a signed call from, and whether its address lock refused it.
/// </summary>
/// <param name="Address">The address, or an empty string when the request carried none.</param>
/// <param name="CalledUnix">When it called, in Unix seconds.</param>
/// <param name="Refused">Whether the address lock refused the call.</param>
public sealed record LastCaller(string Address, long CalledUnix, bool Refused);
