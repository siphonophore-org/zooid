using System;
using System.Collections.Generic;

namespace Jellyfin.Plugin.Zooid.Models.Depots;

/// <summary>
/// The pool cache's index file.
/// </summary>
public sealed class PoolIndex
{
    /// <summary>Gets or sets the drive marker this index belongs to.</summary>
    public string Marker { get; set; } = string.Empty;

    /// <summary>Gets or sets the files.</summary>
    public List<PoolEntry> Entries { get; set; } = new();

    /// <summary>Gets or sets the titles this server links and so can fill, from its last plan.</summary>
    public List<string> Linkable { get; set; } = new();

    /// <summary>Gets or sets the part files kept while Monthly data is used up, which fills pick up in a later month.</summary>
    public List<PoolPart> Kept { get; set; } = new();

    /// <summary>Gets or sets when a full pool last swapped in a film, in UTC.</summary>
    public DateTime? LastFilmSwapUtc { get; set; }

    /// <summary>Gets or sets when a full pool last swapped in a series, in UTC.</summary>
    public DateTime? LastSeriesSwapUtc { get; set; }
}
