using System.Data.SqlTypes;
using CLOOPS.microservices;
using Npgsql;
using Xunit;

namespace cloops.microservices.sdk.Tests;

/// <summary>How <see cref="DB.pars"/> parameters are translated for, and arrive in, PostgreSQL.</summary>
public class PostgresParameterTests
{
    private static object? Translate(object? value) => PostgresParameter.From(DB.pars(("@v", value))[0]).Value;

    [Fact]
    public void TranslatesValuesNpgsqlWouldReject()
    {
        Assert.Equal(DBNull.Value, Translate(null));
        Assert.Equal(DBNull.Value, Translate(SqlBinary.Null));
        Assert.Equal((int)DayOfWeek.Friday, Translate(DayOfWeek.Friday));
        Assert.Equal(TimeSpan.Zero, ((DateTimeOffset)Translate(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.FromHours(5.5)))!).Offset);
        Assert.Equal(DateTimeKind.Utc, ((DateTime)Translate(DateTime.Now)!).Kind);
        Assert.Equal(DateTimeKind.Unspecified, ((DateTime)Translate(new DateTime(2026, 1, 1))!).Kind);
    }

    [Fact]
    public void TranslatesArrayElementsLikeScalars()
    {
        var instant = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.FromHours(5.5));

        Assert.Equal(typeof(int[]), Translate(new[] { DayOfWeek.Friday })!.GetType());
        Assert.Equal([5], (int[])Translate(new[] { DayOfWeek.Friday })!);
        Assert.Equal(TimeSpan.Zero, ((DateTimeOffset[])Translate(new[] { instant })!)[0].Offset);
        Assert.Equal(DateTimeKind.Utc, ((DateTime[])Translate(new[] { DateTime.Now })!)[0].Kind);
    }

    [Theory]
    [OnPostgres]
    public async Task TranslatedArrays_MatchInTheDatabase(Server server)
    {
        var at = new DateTimeOffset(2026, 1, 1, 5, 30, 0, TimeSpan.FromHours(5.5));

        Assert.True(await server.Open().ExecuteScalarAsync<bool>(
            "SELECT 5 = ANY(@days) AND timestamptz '2026-01-01T00:00:00Z' = ANY(@instants) AND timestamptz '2026-01-01T00:00:00Z' = ANY(@locals)",
            DB.pars(("@days", new[] { DayOfWeek.Friday }), ("@instants", new[] { at }), ("@locals", new[] { at.LocalDateTime }))));
    }

    [Fact]
    public void PassesNpgsqlParametersThrough()
    {
        var native = new NpgsqlParameter("v", 1);

        Assert.Same(native, PostgresParameter.From(native));
    }

    [Theory]
    [OnPostgres]
    public async Task Arrays_BindForAnyLookups(Server server)
    {
        var found = await server.Open().ExecuteReadAsync<int>(
            "SELECT i FROM generate_series(1, 9) i WHERE i = ANY(@ids) ORDER BY i", DB.pars(("@ids", new[] { 2, 5 }))).ToListAsync();

        Assert.Equal([2, 5], found);
    }

    [Theory]
    [OnPostgres]
    public async Task EveryDateTimeKind_StoresTheSameInstant(Server server)
    {
        var utc = new DateTime(2026, 9, 6, 12, 34, 56, 789, DateTimeKind.Utc);
        foreach (var value in new object[]
                 {
                     utc, utc.ToLocalTime(), DateTime.SpecifyKind(utc, DateTimeKind.Unspecified),
                     new DateTimeOffset(utc).ToOffset(TimeSpan.FromHours(5.5)),
                 })
        {
            var stored = await server.Open().ExecuteReadAsync<Stamps>(
                "CREATE TEMP TABLE t (zoned timestamptz, bare timestamp); INSERT INTO t VALUES (@v, @v); SELECT * FROM t",
                DB.pars(("@v", value))).SingleAsync();

            Assert.Equal(new DateTimeOffset(utc), stored.Zoned);
            Assert.Equal(utc, stored.Bare);
        }
    }

    private sealed class Stamps
    {
        public DateTimeOffset Zoned { get; set; }
        public DateTime Bare { get; set; }
    }
}
