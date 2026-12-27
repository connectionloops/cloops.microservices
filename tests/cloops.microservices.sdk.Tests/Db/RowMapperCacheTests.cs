using System.Data;
using CLOOPS.microservices;
using Xunit;

namespace cloops.microservices.sdk.Tests;

/// <summary>Mapper caching and column binding, which need no database.</summary>
public class RowMapperCacheTests
{
    private static DataTableReader Reader(params (string Name, object Value)[] columns)
    {
        var table = new DataTable();
        foreach (var (name, value) in columns)
        {
            table.Columns.Add(name, value.GetType());
        }
        table.Rows.Add([.. columns.Select(column => column.Value)]);
        var reader = table.CreateDataReader();
        reader.Read();
        return reader;
    }

    [Fact]
    public void ReusesTheMapper_ForTheSameSchemaOnly()
    {
        var mapper = RowMapper<Reused>.For(Reader(("id", 1)));

        Assert.Same(mapper, RowMapper<Reused>.For(Reader(("id", 2))));
        Assert.NotSame(mapper, RowMapper<Reused>.For(Reader(("id", 2L))));
        Assert.NotSame(mapper, RowMapper<Reused>.For(Reader(("other", 2))));
    }

    [Fact]
    public void CacheIsBounded()
    {
        for (var i = 0; i < RowMapper<Bounded>.MaxCachedSchemas * 3; i++)
        {
            RowMapper<Bounded>.For(Reader(($"column{i}", 1)));
        }

        Assert.InRange(RowMapper<Bounded>.CachedSchemas, 1, RowMapper<Bounded>.MaxCachedSchemas);
    }

    [Fact]
    public void ExactColumn_WinsOverTheSnakeCaseFallback()
    {
        var reader = Reader(("USERID", 1), ("user_id", 2));

        Assert.Equal(1, RowMapper<Bounded>.For(reader)(reader).UserId);
    }

    private sealed class Reused
    {
        public long Id { get; set; }
    }

    private sealed class Bounded
    {
        public int UserId { get; set; }
    }
}
