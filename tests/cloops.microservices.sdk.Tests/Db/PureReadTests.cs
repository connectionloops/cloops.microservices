using System.Diagnostics;
using CLOOPS.microservices;
using Xunit;

namespace cloops.microservices.sdk.Tests;

/// <summary>Which queries may be cancelled: a wrong "yes" loses data, a wrong "no" only reads some rows for nothing.</summary>
public class PureReadTests
{
    [Theory]
    [InlineData("SELECT * FROM users WHERE id = @id")]
    [InlineData("\n  select updated_at, is_deleted from inserts;\n ")]
    [InlineData("WITH recent AS (SELECT 1 AS id) SELECT id FROM recent")]
    [InlineData("-- users page\nSELECT 1")]
    [InlineData("/* users; page */ -- one\r\n  SELECT 1")]
    public void PureReads(string query) => Assert.True(PureRead.IsMatch(query));

    [Theory]
    [InlineData("UPDATE t SET a = 1 OUTPUT INSERTED.id")]
    [InlineData("INSERT INTO t VALUES (1) RETURNING id")]
    [InlineData("WITH gone AS (DELETE FROM t RETURNING id) SELECT id FROM gone")]
    [InlineData("SELECT id INTO copy FROM t")]
    [InlineData("SELECT 1; anything")]
    [InlineData("SELECT 1\nexec p")]
    [InlineData("SELECT 1 MERGE t USING s ON 1 = 1 WHEN MATCHED THEN DELETE")]
    [InlineData("SELECT 1 TRUNCATE TABLE t")]
    [InlineData("SELECT 1 WHERE 1=1UPDATE t SET a = 1")]
    [InlineData("-- SELECT 1\np @id")]
    [InlineData("-- comment\rp 1\nSELECT 1")]
    [InlineData("EXEC p")]
    [InlineData("p @id")]
    [InlineData("CALL p()")]
    [InlineData("DECLARE @a int SELECT @a")]
    [InlineData("")]
    // Harmless: these only read, but deciding so would take a parser.
    [InlineData("SELECT 'update'")]
    [InlineData("-- update the page\nSELECT 1")]
    [InlineData("/* outer /* inner */ SELECT 1 */ p 1")]
    [InlineData("SELECT 1 /* ; */")]
    public void EverythingElse(string query) => Assert.False(PureRead.IsMatch(query));

    [Theory]
    [InlineData("SELECT 1", " ", "; x")]
    [InlineData("", "/* a */ -- b\n", "x")]
    [InlineData("", "/*", "")]
    [InlineData("", "- -", "SELECT 1")]
    public void LongInput_TakesLinearTime(string start, string repeated, string end)
    {
        var query = start + string.Concat(Enumerable.Repeat(repeated, 50_000)) + end;
        // Linear takes milliseconds; the backtracking pattern this guards against took 18 s.
        var elapsed = Stopwatch.StartNew();

        Assert.False(PureRead.IsMatch(query));

        Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(10), $"took {elapsed.Elapsed}");
    }
}
