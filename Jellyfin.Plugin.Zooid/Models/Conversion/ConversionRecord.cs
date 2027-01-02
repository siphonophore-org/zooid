using System;
using System.Globalization;
using System.Text.Json.Serialization;
using Jellyfin.Plugin.Zooid.Services.Conversion;

namespace Jellyfin.Plugin.Zooid.Models.Conversion;

/// <summary>
/// How a converted copy was made. It travels with the file to every server that takes it, so each one knows the copy from its original.
/// </summary>
/// <param name="OriginalSize">The size of the original it was made from.</param>
/// <param name="Format">The settings it was made with, as <see cref="ConversionProfiles.FormatText"/> writes them.</param>
public sealed record ConversionRecord(long OriginalSize, string Format)
{
    /// <summary>The longest format a record from another server may hold.</summary>
    public const int MostFormat = 200;

    /// <summary>Gets a value indicating whether the record says what it must.</summary>
    [JsonIgnore]
    public bool IsValid => OriginalSize > 0 && Format is { Length: > 0 and <= MostFormat } && Format.IndexOfAny(['\r', '\n', '\0']) < 0;

    /// <summary>Reads a record as the database keeps it.</summary>
    /// <param name="text">The text, or null.</param>
    /// <returns>The record, or null for none.</returns>
    public static ConversionRecord? Parse(string? text)
        => text?.Split('|', 2) is [var size, var format] && long.TryParse(size, NumberStyles.None, CultureInfo.InvariantCulture, out var original)
            && new ConversionRecord(original, format) is { IsValid: true } record ? record : null;

    /// <inheritdoc />
    public override string ToString() => OriginalSize.ToString(CultureInfo.InvariantCulture) + "|" + Format;
}
