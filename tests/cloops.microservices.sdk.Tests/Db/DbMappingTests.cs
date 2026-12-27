using System.Data.SqlTypes;
using System.Text.Json.Nodes;
using CLOOPS.microservices;
using Xunit;

namespace cloops.microservices.sdk.Tests;

/// <summary>Conversion of columns to .NET types, on both databases.</summary>
public class DbMappingTests
{
    [Theory]
    [OnSqlServer]
    [OnPostgres]
    public async Task Scalars_ConvertToTheRequestedType(Server server)
    {
        var db = server.Open();
        var id = Guid.NewGuid();
        var at = new DateTimeOffset(2026, 9, 6, 12, 34, 56, TimeSpan.Zero);
        Task<T?> Echo<T>(object? value) => db.ExecuteScalarAsync<T>("SELECT @v", DB.pars(("@v", value)));

        Assert.Equal(5, await Echo<int?>(5));
        Assert.Null(await Echo<int?>(null));
        Assert.Equal(0, await Echo<int>(null));
        Assert.Equal(5L, await Echo<long?>(5));
        Assert.Equal(id, await Echo<Guid>(id));
        Assert.Equal(id, await Echo<Guid?>(id.ToString()));
        Assert.Equal(at, await Echo<DateTimeOffset>(at));
        Assert.Equal(DayOfWeek.Friday, await Echo<DayOfWeek>(DayOfWeek.Friday));
        Assert.Equal(DayOfWeek.Friday, await Echo<DayOfWeek?>("friday"));
        Assert.Equal([1, 2, 3], await Echo<byte[]>(new byte[] { 1, 2, 3 }));
        Assert.Equal("5", await Echo<string>(5));
        Assert.Equal(5, await Echo<object>(5));
        Assert.Null(await db.ExecuteScalarAsync<int?>("SELECT 1 WHERE 1 = 0"));
    }

    [Theory]
    [OnSqlServer]
    [OnPostgres]
    public async Task Reads_StreamSingleValues(Server server)
    {
        var db = server.Open();

        Assert.Equal([1, null, 3], await db.ExecuteReadAsync<int?>("SELECT 1 UNION ALL SELECT NULL UNION ALL SELECT 3").ToListAsync());
        Assert.Equal(["a", ""], await db.ExecuteReadAsync<string>("SELECT 'a' UNION ALL SELECT NULL").ToListAsync());
    }

    [Theory]
    [OnSqlServer]
    [OnPostgres]
    public async Task Objects_MapEveryKindOfProperty(Server server)
    {
        var row = await server.Open().ExecuteReadAsync<Everything>("""
            SELECT 7 AS ID, 'a' AS user_name, @bytes AS bytes, 5 AS day, 5 AS maybeDay, CAST(3 AS smallint) AS wide,
                   CAST('2026-09-06' AS date) AS date, CAST('12:34:56' AS time) AS time,
                   '{"a":1}' AS json, '["x"]' AS tags, '{"id":9}' AS child, 'ignored' AS nothing, 'x' AS read_only
            """, DB.pars(("@bytes", new byte[] { 1, 2 }))).SingleAsync();

        Assert.Equal((7, "a", 3L), (row.Id, row.UserName, row.Wide));
        Assert.Equal([1, 2], row.Bytes!);
        Assert.Equal((DayOfWeek.Friday, DayOfWeek.Friday), (row.Day, row.MaybeDay!.Value));
        Assert.Equal((new DateOnly(2026, 9, 6), new TimeOnly(12, 34, 56)), (row.Date, row.Time));
        Assert.Equal(1, row.Json!["a"]!.GetValue<int>());
        Assert.Equal(["x"], row.Tags!);
        Assert.Equal(9, row.Child!.Id);
    }

    [Theory]
    [OnSqlServer]
    [OnPostgres]
    public async Task Objects_MapNull(Server server)
    {
        var row = await server.Open().ExecuteReadAsync<Everything>(
            "SELECT NULL AS id, NULL AS maybeDay, NULL AS bytes, NULL AS json, NULL AS tags, NULL AS child").SingleAsync();

        Assert.Equal(0, row.Id);
        Assert.Null(row.MaybeDay);
        Assert.Null(row.Bytes);
        Assert.Null(row.Json);
        Assert.Empty(row.Tags!);
        Assert.NotNull(row.Child);
    }

    [Theory]
    [OnSqlServer]
    [OnPostgres]
    public async Task JsonObjects_KeepNullAndParseNestedJson(Server server)
    {
        var row = await server.Open().ExecuteReadAsync<JsonObject>("""SELECT 1 AS id, '{"a":[1]}' AS data, NULL AS missing""").SingleAsync();

        Assert.Equal("""{"id":1,"data":{"a":[1]},"missing":null}""", row.ToJsonString());
    }

    [Theory]
    [OnSqlServer]
    [OnPostgres]
    public async Task NullBytes_CanBeWritten(Server server)
    {
        var bytes = server == Server.SqlServer ? "varbinary(10)" : "bytea";
        var table = server == Server.SqlServer ? "#t" : "t";
        await server.Open().ExecuteNonQueryAsync(
            $"CREATE {(server == Server.SqlServer ? "" : "TEMP")} TABLE {table} (v {bytes}, n int); INSERT INTO {table} VALUES (@v, @n)",
            DB.pars(("@v", SqlBinary.Null), ("@n", null)));
    }

    /// <summary>Times without an offset are UTC, as they are in parameters.</summary>
    [Theory]
    [OnSqlServer]
    [OnPostgres]
    public async Task DateTimes_ConvertToAndFromDateTimeOffset_AsUtc(Server server)
    {
        var (bare, zoned) = server == Server.SqlServer ? ("datetime2", "datetimeoffset") : ("timestamp", "timestamptz");

        var row = await server.Open().ExecuteReadAsync<Times>(
            $"SELECT CAST('2026-09-06 12:00:00' AS {bare}) AS created_at, CAST('2026-09-06 12:00:00+05:30' AS {zoned}) AS updated_at").SingleAsync();

        Assert.Equal(new DateTimeOffset(2026, 9, 6, 12, 0, 0, TimeSpan.Zero), row.CreatedAt);
        Assert.Equal(new DateTime(2026, 9, 6, 6, 30, 0), row.UpdatedAt);
    }

    [Theory]
    [OnSqlServer]
    [OnPostgres]
    public async Task Fractions_AreNotSilentlyDropped(Server server)
    {
        var db = server.Open();

        Assert.Equal(2, (await db.ExecuteReadAsync<Everything>("SELECT CAST(2.0 AS decimal(5,1)) AS id").SingleAsync()).Id);
        await Assert.ThrowsAsync<InvalidCastException>(() => db.ExecuteReadAsync<Everything>("SELECT CAST(2.5 AS decimal(5,1)) AS id").SingleAsync().AsTask());
        await Assert.ThrowsAsync<InvalidCastException>(() => db.ExecuteReadAsync<int>("SELECT CAST(2.5 AS float)").SingleAsync().AsTask());
        Assert.Equal(3, await db.ExecuteScalarAsync<int>("SELECT CAST(2.7 AS decimal(5,1))")); // scalars have always rounded
    }

    private sealed class Times
    {
        public DateTimeOffset CreatedAt { get; set; }
        public DateTime UpdatedAt { get; set; }
    }

    private sealed class Everything
    {
        public int Id { get; init; }
        public string UserName { get; private set; } = "";
        public byte[]? Bytes { get; set; }
        public DayOfWeek Day { get; set; }
        public DayOfWeek? MaybeDay { get; set; }
        public long Wide { get; set; }
        public DateOnly Date { get; set; }
        public TimeOnly Time { get; set; }
        public JsonObject? Json { get; set; }
        public List<string>? Tags { get; set; }
        public Everything? Child { get; set; }
        public string ReadOnly => "";
    }
}
