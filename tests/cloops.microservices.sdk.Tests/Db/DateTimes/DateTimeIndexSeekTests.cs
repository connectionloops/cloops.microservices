using CLOOPS.microservices;
using Microsoft.Data.SqlClient;
using Xunit;
using static cloops.microservices.sdk.Tests.DateTimeSamples;

namespace cloops.microservices.sdk.Tests;

/// <summary>A type mismatch between parameter and column must not defeat an index seek.</summary>
public class DateTimeIndexSeekTests
{
    /// <summary>
    /// The compatibility risk that would not show up as a wrong answer: a type mismatch defeating an
    /// index seek. It does not. Against a legacy <c>datetime</c> column SQL Server plans a dynamic
    /// seek - it converts the range, not the column - and against a <c>datetime2</c> column the seek
    /// is direct.
    /// </summary>
    [SqlServerTheory]
    [InlineData("DATETIME")]
    [InlineData("DATETIME2(3)")]
    [InlineData("DATETIME2(7)")]
    public void Comparison_AgainstAnIndexedColumn_StillSeeks(string columnType)
    {
        using var table = Seeded($"id INT NOT NULL PRIMARY KEY, v {columnType} NOT NULL, INDEX ix_v NONCLUSTERED (v, id)", 3000);

        // Selective enough that a seek is unambiguously the right plan.
        var bound = (DateTime)table.Scalar($"SELECT v FROM {table} WHERE id = 10")!;

        foreach (var (label, parameters) in new (string, SqlParameter[])[]
                 {
                     ("inferred", Inferred("@v", bound)),
                     ("pars", DB.pars(("@v", bound))),
                 })
        {
            var plan = table.Plan($"SELECT COUNT(*) FROM {table} WHERE v < @v", parameters);

            Assert.True(
                plan.Contains("<SeekPredicates>", StringComparison.Ordinal),
                $"{columnType} / {label} did not seek the index. Plan: {plan}");
            Assert.DoesNotContain("<TableScan", plan, StringComparison.Ordinal);
        }
    }
}
