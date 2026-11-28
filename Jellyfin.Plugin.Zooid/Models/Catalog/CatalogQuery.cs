using System;
using System.Collections.Generic;

namespace Jellyfin.Plugin.Zooid.Models.Catalog;

/// <summary>
/// What a connection asks of this server's catalog: one page of items from the libraries it is offered.
/// </summary>
public sealed class CatalogQuery
{
    /// <summary>The most items one page returns.</summary>
    public const int MaxLimit = 500;

    /// <summary>Gets or sets the folder to read under, or null for every offered library.</summary>
    public Guid? ParentId { get; set; }

    /// <summary>Gets or sets the items to read, by ID.</summary>
    public List<Guid> Ids { get; set; } = new();

    /// <summary>Gets or sets the items to read, by path on this server.</summary>
    public List<string> Paths { get; set; } = new();

    /// <summary>Gets or sets the kinds of item to return, such as Movie or Episode.</summary>
    public List<string> IncludeItemTypes { get; set; } = new();

    /// <summary>Gets or sets a value indicating whether to read the whole tree under the folder.</summary>
    public bool Recursive { get; set; }

    /// <summary>Gets or sets the extra fields to fill, by Jellyfin's field names.</summary>
    public List<string> Fields { get; set; } = new();

    /// <summary>Gets or sets the index of the first item to return.</summary>
    public int StartIndex { get; set; }

    /// <summary>Gets or sets how many items to return, at most <see cref="MaxLimit"/>.</summary>
    public int Limit { get; set; } = MaxLimit;

    /// <summary>Gets or sets the sort fields, by Jellyfin's names.</summary>
    public List<string> SortBy { get; set; } = new();

    /// <summary>Gets or sets a value indicating whether to sort from the highest.</summary>
    public bool Descending { get; set; }

    /// <summary>Gets or sets text the item's name must contain.</summary>
    public string? SearchTerm { get; set; }

    /// <summary>Gets or sets the earliest last saved time, in UTC, for incremental scans.</summary>
    public DateTime? MinDateLastSaved { get; set; }

    /// <summary>Gets or sets a person's exact name, to read that one person.</summary>
    public string? PersonName { get; set; }

    /// <summary>Gets or sets a value indicating whether to include image tags.</summary>
    public bool EnableImages { get; set; }
}
