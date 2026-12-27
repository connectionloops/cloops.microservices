using CLOOPS.microservices;
using Xunit;

namespace cloops.microservices.sdk.Tests;

/// <summary>Batch splitting and execution of scripts.</summary>
public class SqlScriptTests
{
    [Theory]
    [InlineData("a\nGO\nb", new[] { "a", "b" })]
    [InlineData("a\r\n  go \t\r\nb\r\nGO", new[] { "a", "b" })]
    [InlineData("a\nGO\nGO\n\nb", new[] { "a", "b" })]
    [InlineData("SELECT 1 AS GO\nGOTO x\n-- GO\nSELECT 'GO'", new[] { "SELECT 1 AS GO\nGOTO x\n-- GO\nSELECT 'GO'" })]
    public void SplitsOnlyOnLinesThatAreJustGo(string script, string[] expected) =>
        Assert.Equal(expected, SqlScriptBatches.Split(script));

    [Theory]
    [OnSqlServer]
    [OnPostgres]
    public async Task BatchesShareOneConnection(Server server)
    {
        // A temporary table lives in its session, so only the connection that made it can read it.
        var (create, table) = server == Server.SqlServer ? ("CREATE TABLE #t (id int)", "#t") : ("CREATE TEMP TABLE t (id int)", "t");

        var results = await server.Open().ExecuteSQLScriptWithGo($"""
            {create}
            GO
            INSERT INTO {table} VALUES (1), (2)
            GO
            SELECT id FROM {table} ORDER BY id
            GO
            SELECT 'done'
            """);

        Assert.Equal(["1", "2", "done"], results);
    }

    [SqlServerFact]
    public async Task StringsOfDifferentLengths_ShareOneQueryPlan()
    {
        var db = Server.SqlServer.Open();
        var marker = $"plan_{Guid.NewGuid():N}";
        for (var length = 1; length <= 20; length++)
        {
            await db.ExecuteScalarAsync<int>($"SELECT COUNT(*) /* {marker} */ FROM sys.objects WHERE name = @name", DB.pars(("@name", new string('x', length))));
        }

        var plans = await db.ExecuteScalarAsync<int>("""
            SELECT COUNT(*) FROM sys.dm_exec_cached_plans p CROSS APPLY sys.dm_exec_sql_text(p.plan_handle) t
            WHERE p.objtype = 'Prepared' AND t.text LIKE @marker
            """, DB.pars(("@marker", $"%{marker}%")));

        Assert.Equal(1, plans);
    }
}
