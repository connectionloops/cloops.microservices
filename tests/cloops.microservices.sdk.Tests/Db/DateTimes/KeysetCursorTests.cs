using CLOOPS.microservices;
using Microsoft.Data.SqlClient;
using Xunit;
using static cloops.microservices.sdk.Tests.DateTimeSamples;

namespace cloops.microservices.sdk.Tests;

/// <summary>The symptom of the <c>datetime</c> bug: pagination boundaries that repeat or skip rows.</summary>
public class KeysetCursorTests
{
    /// <summary>
    /// The shape the bug actually presented in: a keyset cursor over a <c>datetime2</c> column, on a
    /// 25-row table. When the cursor value rounds <i>up</i>, <c>v &lt; @cursor</c> lets rows the
    /// caller has already seen back in and the walk returns more rows than the table holds.
    /// </summary>
    [SqlServerFact]
    public void KeysetCursor_OverADateTime2Column_NeitherRepeatsNorSkipsRows()
    {
        using var table = Seeded("id INT NOT NULL PRIMARY KEY, v DATETIME2(3) NOT NULL, INDEX ix_v NONCLUSTERED (v, id)", 25);

        const string firstPage = "SELECT TOP 5 id, v FROM {0} ORDER BY v DESC, id DESC";
        const string nextPage = """
            SELECT TOP 5 id, v FROM {0}
            WHERE v < @cursorV OR (v = @cursorV AND id < @cursorId)
            ORDER BY v DESC, id DESC
            """;

        List<int> Walk(Func<DateTime, SqlParameter[]> cursorParameter)
        {
            var seen = new List<int>();
            var rows = table.Rows(string.Format(firstPage, table));

            while (rows.Count > 0)
            {
                seen.AddRange(rows.Select(r => (int)r[0]));
                if (seen.Count > 100) break; // a cursor that rounds back on itself would loop forever

                var cursorId = (int)rows[^1][0];
                var cursorV = (DateTime)rows[^1][1];
                SqlParameter[] parameters = [.. cursorParameter(cursorV), new SqlParameter("@cursorId", cursorId)];
                rows = table.Rows(string.Format(nextPage, table), parameters);
            }

            return seen;
        }

        var withPars = Walk(v => DB.pars(("@cursorV", v)));
        var withInferred = Walk(v => Inferred("@cursorV", v));

        // 25 rows, walked from the top: 24, 23, ... 0, exactly once each.
        var expected = Enumerable.Range(0, 25).Reverse().ToList();
        Assert.Equal(expected, withPars);

        // The old behaviour hands back rows it has already handed back.
        Assert.NotEqual(expected, withInferred);
        Assert.True(
            withInferred.Count > withInferred.Distinct().Count(),
            $"expected repeated rows, walked {withInferred.Count} rows: {string.Join(",", withInferred)}");
    }

    /// <summary>
    /// The same off-by-one reduced to the predicate that causes it: a <c>&lt;</c> comparison whose
    /// bound is a real stored value legacy <c>datetime</c> cannot represent.
    /// </summary>
    [SqlServerFact]
    public void RangeComparison_AgainstADateTime2Column_CountsTheRightRows()
    {
        using var table = Seeded("id INT NOT NULL PRIMARY KEY, v DATETIME2(3) NOT NULL, INDEX ix_v NONCLUSTERED (v, id)", 25);

        // Row 21 sits at .021, which rounds to .020 - so the old parameter loses row 20 as well.
        var bound = At(21);

        Assert.Equal(21, table.Scalar($"SELECT COUNT(*) FROM {table} WHERE v < @v", DB.pars(("@v", bound))));
        Assert.Equal(20, table.Scalar($"SELECT COUNT(*) FROM {table} WHERE v < @v", Inferred("@v", bound)));
    }
}
