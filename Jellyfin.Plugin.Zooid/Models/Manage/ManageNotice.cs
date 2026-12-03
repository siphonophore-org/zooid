namespace Jellyfin.Plugin.Zooid.Models.Manage;

/// <summary>A server telling a connection whether it names that connection as its manager.</summary>
public sealed class ManageNotice
{
    /// <summary>Gets or sets a value indicating whether the receiver manages the sender.</summary>
    public bool Manages { get; set; }
}
