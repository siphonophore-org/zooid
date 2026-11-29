using System;
using System.Data;
using Microsoft.Data.Sqlite;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.Database;

/// <summary>
/// Reads and binds the column values every table in the sync database shares, with times stored as UTC round trip text.
/// </summary>
public static class SqlValues
{
    /// <summary>
    /// Formats a time the way every table stores it, as fixed width UTC text whose order is time order.
    /// </summary>
    /// <param name="value">The time to format.</param>
    /// <returns>The ISO 8601 text.</returns>
    public static string FormatTime(DateTime value) => UtcTime.Format(value);

    /// <summary>
    /// Parses a stored time, refusing text that is not one.
    /// </summary>
    /// <param name="value">The stored text.</param>
    /// <returns>The UTC time.</returns>
    public static DateTime ParseTime(string value) => UtcTime.Parse(value);

    /// <summary>
    /// Parses a stored time, reading text that is not one as <see cref="DateTime.MinValue"/>.
    /// </summary>
    /// <param name="value">The stored text.</param>
    /// <returns>The UTC time, or <see cref="DateTime.MinValue"/> when the text does not parse.</returns>
    public static DateTime ParseTimeOrMin(string value) => UtcTime.TryParse(value, out var time) ? time : DateTime.MinValue;

    /// <summary>
    /// Reads a nullable text column.
    /// </summary>
    /// <param name="reader">The reader, positioned on the row.</param>
    /// <param name="column">The column's name.</param>
    /// <returns>The text, or null when the column is null.</returns>
    public static string? ReadText(IDataRecord reader, string column)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var ordinal = reader.GetOrdinal(column);
        return reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
    }

    /// <summary>
    /// Reads a nullable 32 bit integer column.
    /// </summary>
    /// <param name="reader">The reader, positioned on the row.</param>
    /// <param name="column">The column's name.</param>
    /// <returns>The value, or null when the column is null.</returns>
    public static int? ReadInt32(IDataRecord reader, string column)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var ordinal = reader.GetOrdinal(column);
        return reader.IsDBNull(ordinal) ? null : reader.GetInt32(ordinal);
    }

    /// <summary>
    /// Reads a nullable time column, refusing text that is not a time.
    /// </summary>
    /// <param name="reader">The reader, positioned on the row.</param>
    /// <param name="column">The column's name.</param>
    /// <returns>The time, or null when the column is null.</returns>
    public static DateTime? ReadTime(IDataRecord reader, string column)
    {
        var text = ReadText(reader, column);
        return text is null ? null : ParseTime(text);
    }

    /// <summary>
    /// Reads a nullable time column, reading text that is not a time as <see cref="DateTime.MinValue"/>.
    /// </summary>
    /// <param name="reader">The reader, positioned on the row.</param>
    /// <param name="column">The column's name.</param>
    /// <returns>The time, or null when the column is null.</returns>
    public static DateTime? ReadTimeOrMin(IDataRecord reader, string column)
    {
        var text = ReadText(reader, column);
        return text is null ? null : ParseTimeOrMin(text);
    }

    /// <summary>
    /// Reads a time column that is never null, reading text that is not a time as <see cref="DateTime.MinValue"/>.
    /// </summary>
    /// <param name="reader">The reader, positioned on the row.</param>
    /// <param name="column">The column's name.</param>
    /// <returns>The time.</returns>
    public static DateTime ReadRequiredTimeOrMin(IDataRecord reader, string column)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return ParseTimeOrMin(reader.GetString(reader.GetOrdinal(column)));
    }

    /// <summary>
    /// Adds a parameter that may be null, binding null as a database null.
    /// </summary>
    /// <param name="cmd">The command the parameter is added to.</param>
    /// <param name="name">The parameter's name.</param>
    /// <param name="value">The value, or null for a database null.</param>
    public static void Add(SqliteCommand cmd, string name, object? value)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
    }
}
