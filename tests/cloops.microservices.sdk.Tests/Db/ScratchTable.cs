using System.Text;
using Microsoft.Data.SqlClient;

namespace cloops.microservices.sdk.Tests;

/// <summary>A throwaway table on the test server, dropped when the test finishes.</summary>
internal sealed class ScratchTable : IDisposable
{
    private readonly SqlConnection connection;
    private readonly string name;

    internal ScratchTable(string columns)
    {
        connection = SqlServer.Open();
        name = $"dbo.[cloops_test_{Guid.NewGuid():N}]";
        Execute($"CREATE TABLE {name} ({columns});");
    }

    public override string ToString() => name;

    internal void Execute(string sql, SqlParameter[]? parameters = null)
    {
        using var command = Command(sql, parameters);
        command.ExecuteNonQuery();
    }

    internal object? Scalar(string sql, SqlParameter[]? parameters = null)
    {
        using var command = Command(sql, parameters);
        var value = command.ExecuteScalar();
        return value == DBNull.Value ? null : value;
    }

    internal List<object[]> Rows(string sql, SqlParameter[]? parameters = null)
    {
        using var command = Command(sql, parameters);
        using var reader = command.ExecuteReader();
        var rows = new List<object[]>();
        while (reader.Read())
        {
            var row = new object[reader.FieldCount];
            reader.GetValues(row);
            rows.Add(row);
        }
        return rows;
    }

    /// <summary>The actual execution plan, so an index seek can be asserted rather than assumed.</summary>
    internal string Plan(string sql, SqlParameter[]? parameters = null)
    {
        Execute("SET STATISTICS XML ON;");
        var plan = new StringBuilder();
        using (var command = Command(sql, parameters))
        using (var reader = command.ExecuteReader())
        {
            do
            {
                while (reader.Read())
                {
                    if (reader.GetValue(0) is string fragment && fragment.StartsWith("<ShowPlanXML", StringComparison.Ordinal))
                    {
                        plan.Append(fragment);
                    }
                }
            } while (reader.NextResult());
        }
        Execute("SET STATISTICS XML OFF;");
        return plan.ToString();
    }

    private SqlCommand Command(string sql, SqlParameter[]? parameters)
    {
        var command = new SqlCommand(sql, connection) { CommandTimeout = 60 };
        if (parameters != null)
        {
            command.Parameters.AddRange(parameters);
        }
        return command;
    }

    public void Dispose()
    {
        try
        {
            Execute($"DROP TABLE IF EXISTS {name};");
        }
        catch
        {
            // A dropped scratch table is housekeeping; never fail a test over it.
        }

        connection.Dispose();
    }
}
