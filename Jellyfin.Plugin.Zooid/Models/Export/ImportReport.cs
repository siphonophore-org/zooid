using System.Collections.Generic;

namespace Jellyfin.Plugin.Zooid.Models.Export;

/// <summary>
/// What an import did.
/// </summary>
public sealed class ImportReport
{
    /// <summary>Gets or sets the users made, turned off until an admin sets a password.</summary>
    public List<string> UsersCreated { get; set; } = new();

    /// <summary>Gets or sets the users matched by name.</summary>
    public List<string> UsersMatched { get; set; } = new();

    /// <summary>Gets or sets how many history entries were applied.</summary>
    public int Applied { get; set; }

    /// <summary>Gets or sets the items no local item matched, by name.</summary>
    public List<string> Unmatched { get; set; } = new();
}
