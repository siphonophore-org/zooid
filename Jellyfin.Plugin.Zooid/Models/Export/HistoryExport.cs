using System;
using System.Collections.Generic;

namespace Jellyfin.Plugin.Zooid.Models.Export;

/// <summary>
/// A one-time export of a server's users and their watch history, to import on another server.
/// It holds viewing history, so treat the file as private.
/// </summary>
public sealed class HistoryExport
{
    /// <summary>The format version this build writes.</summary>
    public const int CurrentFormat = 1;

    /// <summary>Gets or sets the format version.</summary>
    public int Format { get; set; } = CurrentFormat;

    /// <summary>Gets or sets the name of the server it came from.</summary>
    public string ServerName { get; set; } = string.Empty;

    /// <summary>Gets or sets when it was written, in UTC.</summary>
    public DateTime ExportedUtc { get; set; }

    /// <summary>Gets or sets the users.</summary>
    public List<ExportedUser> Users { get; set; } = new();
}
