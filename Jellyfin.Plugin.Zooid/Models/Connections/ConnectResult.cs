namespace Jellyfin.Plugin.Zooid.Models.Connections;

/// <summary>
/// A short answer for the page.
/// </summary>
/// <param name="Status">The outcome's status code.</param>
/// <param name="Message">What to tell the admin.</param>
public sealed record ConnectResult(int Status, string Message);
