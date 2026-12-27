using CLOOPS.microservices;
using Microsoft.Data.SqlClient;

namespace cloops.microservices.sdk.Tests;

/// <summary>
/// Shared values and tables for the date/time tests. Legacy <c>datetime</c> stores 1/300 of a second, so the only
/// millisecond values it can hold end in 0, 3 or 7; every "unroundable" value is deliberately not one of those.
/// </summary>
internal static class DateTimeSamples
{
    /// <summary>12:34:56.789 - legacy <c>datetime</c> cannot hold it; it snaps to .790.</summary>
    internal static readonly DateTime unroundable = new(2026, 9, 6, 12, 34, 56, 789);

    /// <summary>What <see cref="DB.pars"/> used to build: the value, with the type left to SqlClient.</summary>
    internal static SqlParameter[] Inferred(string name, object value) => [new SqlParameter(name, value)];

    internal static DateTime At(int millisecond) => new(2026, 1, 1, 0, 0, 0, millisecond);

    internal static ScratchTable Table(string columns) => new(columns);

    /// <summary>
    /// A scratch table holding <paramref name="rows"/> rows, one per millisecond from
    /// 2026-01-01T00:00:00.000, so row <c>n</c> sits at <c>.n</c> milliseconds.
    /// </summary>
    internal static ScratchTable Seeded(string columns, int rows)
    {
        var table = new ScratchTable(columns);
        table.Execute($"""
            INSERT INTO {table} (id, v)
            SELECT n, DATEADD(millisecond, n, CAST('2026-01-01T00:00:00.000' AS DATETIME2(3)))
            FROM (
                SELECT TOP ({rows}) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) - 1 AS n
                FROM sys.all_objects a CROSS JOIN sys.all_objects b
            ) numbers;
            """);
        return table;
    }
}
