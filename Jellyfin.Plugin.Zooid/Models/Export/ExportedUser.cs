using System.Collections.Generic;

namespace Jellyfin.Plugin.Zooid.Models.Export;

/// <summary>
/// One user in an export: their name, a few settings, and their history. Never a password.
/// </summary>
public sealed class ExportedUser
{
    /// <summary>Gets or sets the user's name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether the user is an administrator.</summary>
    public bool IsAdministrator { get; set; }

    /// <summary>Gets or sets a value indicating whether the user may see every library.</summary>
    public bool EnableAllFolders { get; set; } = true;

    /// <summary>Gets or sets the names of the libraries the user may see, when not all.</summary>
    public List<string> LibraryNames { get; set; } = new();

    /// <summary>Gets or sets a value indicating whether the user may download.</summary>
    public bool EnableDownloads { get; set; }

    /// <summary>Gets or sets the user's history, one entry per item with any.</summary>
    public List<ExportedHistory> History { get; set; } = new();
}
