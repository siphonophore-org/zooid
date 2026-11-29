using System;
using System.Data;
using Jellyfin.Plugin.Zooid.Services.Database;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Database;

/// <summary>
/// The shared column helpers map times and nulls the way every table in the sync database stores them.
/// </summary>
public sealed class SqlValuesTests : IDisposable
{
    private static readonly DateTime At = new(2026, 10, 3, 12, 0, 0, DateTimeKind.Utc);

    private readonly QueueTestDatabase _db = new();

    /// <inheritdoc/>
    public void Dispose() => _db.Dispose();

    /// <summary>
    /// Opens a store over the test database to run statements on.
    /// </summary>
    private QueueStoreProbe Probe() => new(_db.Provider, NullLogger.Instance);

    /// <summary>
    /// Runs one query and reads its single row.
    /// </summary>
    private T ReadRow<T>(string sql, Func<IDataRecord, T> read) => Probe().RunRead(conn =>
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        SqlValues.Add(cmd, "@at", SqlValues.FormatTime(At));
        using var reader = cmd.ExecuteReader();
        reader.Read();
        return read(reader);
    });

    /// <summary>
    /// A stored time parses back to the same UTC instant.
    /// True: a stamp read from a table equals the stamp written, so completions match their rows.
    /// False: a round trip shifts the time and a row never matches the version it was sent with.
    /// </summary>
    [Fact]
    public void FormatTime_ThenParseTime_GivesTheSameUtcInstant()
    {
        var at = new DateTime(2026, 10, 3, 12, 34, 56, DateTimeKind.Utc).AddTicks(1234567);

        var back = SqlValues.ParseTime(SqlValues.FormatTime(at));

        Assert.Equal(at, back);
        Assert.Equal(DateTimeKind.Utc, back.Kind);
    }

    /// <summary>
    /// Stored times are fixed width text whose order is time order, whatever kind the time came as.
    /// True: SQL comparisons on stored times pick the newer stamp.
    /// False: "due before now" and "newer than" would compare text that does not sort by time.
    /// </summary>
    [Fact]
    public void FormatTime_EarlierAndLater_OrderAsText()
    {
        var earlier = SqlValues.FormatTime(new DateTime(2026, 10, 3, 9, 0, 0, DateTimeKind.Unspecified));
        var later = SqlValues.FormatTime(new DateTime(2026, 10, 3, 10, 0, 0, DateTimeKind.Utc).AddTicks(1));

        Assert.Equal(earlier.Length, later.Length);
        Assert.True(string.CompareOrdinal(earlier, later) < 0);
        Assert.EndsWith("Z", earlier, StringComparison.Ordinal);
    }

    /// <summary>
    /// Text that is not a time is refused by the strict parse.
    /// True: a damaged queue row is reported, not read as some default date.
    /// False: a broken stamp becomes year one and loses every conflict silently.
    /// </summary>
    [Fact]
    public void ParseTime_NotATime_Throws()
    {
        Assert.Throws<FormatException>(() => SqlValues.ParseTime("not a time"));
    }

    /// <summary>
    /// Text that is not a time reads as the minimum time in the lenient parse, and a real time reads as itself.
    /// True: one damaged sync table cell does not fail the whole page of rows.
    /// False: a single bad date stops the operator from listing the table.
    /// </summary>
    [Fact]
    public void ParseTimeOrMin_TimeAndNotATime_ReadAsValueAndMinValue()
    {
        Assert.Equal(DateTime.MinValue, SqlValues.ParseTimeOrMin("not a time"));
        Assert.Equal(At, SqlValues.ParseTimeOrMin(SqlValues.FormatTime(At)));
    }

    /// <summary>
    /// A null column reads as null and a filled one as its value, for text, numbers, and times.
    /// True: a row never sent has no sent time, and one that was has its own.
    /// False: reading an empty column throws and the whole view fails.
    /// </summary>
    [Fact]
    public void Readers_NullAndFilledColumns_ReadAsNullAndValue()
    {
        var row = ReadRow(
            "SELECT NULL AS Empty, 'value' AS Filled, 7 AS Small, @at AS At",
            r => (
                SqlValues.ReadText(r, "Empty"),
                SqlValues.ReadText(r, "Filled"),
                SqlValues.ReadInt32(r, "Empty"),
                SqlValues.ReadInt32(r, "Small"),
                SqlValues.ReadTime(r, "Empty"),
                SqlValues.ReadTime(r, "At"),
                SqlValues.ReadTimeOrMin(r, "Empty"),
                SqlValues.ReadTimeOrMin(r, "At")));

        Assert.Equal(((string?)null, "value"), (row.Item1, row.Item2));
        Assert.Equal(((int?)null, (int?)7), (row.Item3, row.Item4));
        Assert.Equal(((DateTime?)null, (DateTime?)At), (row.Item5, row.Item6));
        Assert.Equal(((DateTime?)null, (DateTime?)At), (row.Item7, row.Item8));
    }

    /// <summary>
    /// A required time column reads as its time, and text that is not a time reads as the minimum time.
    /// True: a sync row's status date always reads, even when the cell is damaged.
    /// False: one bad date fails every read of the table.
    /// </summary>
    [Fact]
    public void ReadRequiredTimeOrMin_TimeAndNotATime_ReadAsValueAndMinValue()
    {
        var (good, bad) = ReadRow(
            "SELECT @at AS At, 'broken' AS Bad",
            r => (SqlValues.ReadRequiredTimeOrMin(r, "At"), SqlValues.ReadRequiredTimeOrMin(r, "Bad")));

        Assert.Equal(At, good);
        Assert.Equal(DateTime.MinValue, bad);
    }

    /// <summary>
    /// A null parameter is stored as a database null.
    /// True: an optional field that is missing stays missing.
    /// False: the command throws on a null value, or stores the text "null".
    /// </summary>
    [Fact]
    public void Add_NullValue_BindsADatabaseNull()
    {
        var isNull = Probe().RunRead(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT @value IS NULL";
            SqlValues.Add(cmd, "@value", null);
            return Convert.ToInt32(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        });

        Assert.Equal(1, isNull);
    }

    /// <summary>
    /// The helpers refuse a missing row or command.
    /// True: a caller's mistake is named.
    /// False: it surfaces as a null reference deep in a query.
    /// </summary>
    [Fact]
    public void Helpers_NullReaderOrCommand_Throw()
    {
        Assert.Throws<ArgumentNullException>(() => SqlValues.ReadText(null!, "Column"));
        Assert.Throws<ArgumentNullException>(() => SqlValues.ReadInt32(null!, "Column"));
        Assert.Throws<ArgumentNullException>(() => SqlValues.ReadRequiredTimeOrMin(null!, "Column"));
        Assert.Throws<ArgumentNullException>(() => SqlValues.Add((SqliteCommand)null!, "@name", 1));
    }
}
