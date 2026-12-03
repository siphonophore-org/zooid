namespace Jellyfin.Plugin.Zooid.Models.Manage;

/// <summary>A user on a managed server, which its manager may pick as a connection's Plays as user.</summary>
public sealed class ManagedUser
{
    /// <summary>Gets or sets the user's ID.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Gets or sets the user's name.</summary>
    public string Name { get; set; } = string.Empty;
}
