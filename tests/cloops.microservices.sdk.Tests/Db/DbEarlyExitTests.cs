using System.Data;
using CLOOPS.microservices;
using Xunit;

namespace cloops.microservices.sdk.Tests;

/// <summary>A cancel is a round trip of its own, so leaving a read early sends one only when there is something to stop.</summary>
public class DbEarlyExitTests
{
    private static DataTable Rows(int count)
    {
        var table = new DataTable { Columns = { { "id", typeof(int) } } };
        for (var id = 1; id <= count; id++)
        {
            table.Rows.Add(id);
        }
        return table;
    }

    private static async Task<int> CancelsAfterFirst(string query, params DataTable[] results)
    {
        var connection = new FakeConnection(results);
        Assert.Equal(1, await new DB(new FakeBackend(connection)).ExecuteReadAsync<int>(query).FirstOrDefaultAsync());
        return connection.Cancels;
    }

    [Fact]
    public async Task FirstOfOneRow_DoesNotCancel() => Assert.Equal(0, await CancelsAfterFirst("SELECT 1", Rows(1)));

    [Fact]
    public async Task FirstOfMoreRows_Cancels() => Assert.Equal(1, await CancelsAfterFirst("SELECT 1", Rows(2)));

    [Fact]
    public async Task FirstOfMoreRows_DoesNotCancelAWrite() => Assert.Equal(0, await CancelsAfterFirst("UPDATE t SET a = 1 OUTPUT INSERTED.id", Rows(2)));

    [Theory]
    [OnSqlServer]
    [OnPostgres]
    public async Task LeavingEarly_DoesNotWaitForASlowNextRow(Server server)
    {
        // Both make the server send the first row, then stay busy for minutes.
        var query = server == Server.SqlServer
            ? "SELECT REPLICATE(CAST('x' AS varchar(max)), 20000) FROM (VALUES (1), (2)) v (i) UNION ALL SELECT CAST(COUNT_BIG(*) AS varchar(20)) FROM sys.all_objects a CROSS JOIN sys.all_objects b CROSS JOIN sys.all_objects c CROSS JOIN sys.all_objects d"
            : "SELECT repeat('x', 20000) UNION ALL SELECT 'last' FROM pg_sleep(300)";
        var db = server.Open();

        await db.ExecuteReadAsync<string>(query, timeout: 300).FirstAsync().AsTask().WaitAsync(TestDatabase.Patience);

        Assert.Equal(1, await db.ExecuteScalarAsync<int>("SELECT 1")); // the pooled connection is still good
    }
}
