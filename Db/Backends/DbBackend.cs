using System.Data.Common;
using System.Text.RegularExpressions;
using DbUp.Builder;

namespace CLOOPS.microservices;

/// <summary>Everything that differs between SQL Server and PostgreSQL.</summary>
internal abstract partial class DbBackend(string connectionString)
{
    // SqlClient rejects all three, so none of them can appear in a working SQL Server connection string.
    private static readonly string[] PostgresOnlyKeys = ["Host", "Port", "Username"];

    internal string ConnectionString { get; } = connectionString;

    /// <summary>Creates a closed, pooled connection.</summary>
    internal abstract DbConnection CreateConnection(Action<string>? onMessage);

    /// <summary>Turns a caller's parameter into one this database's driver accepts.</summary>
    internal abstract DbParameter ToNative(DbParameter parameter);

    /// <summary>Creates a closed connection that ends its server session, and so releases its locks, when disposed.</summary>
    internal abstract DbConnection CreateUnpooledConnection();

    /// <summary>SQL that tries, without waiting, to take the session lock that serialises migrations in this database, and returns whether it did.</summary>
    internal abstract string TryMigrationLockSql { get; }

    /// <summary>SQL that returns whether the table named by <c>@table</c> exists.</summary>
    internal abstract string TableExistsSql { get; }

    /// <summary>Starts a DbUp configuration for this database.</summary>
    internal abstract UpgradeEngineBuilder DeployTo();

    /// <summary>Selects the backend for a connection string; see <see cref="DB(string)"/> for the rule.</summary>
    internal static DbBackend For(string connectionString)
    {
        ArgumentNullException.ThrowIfNull(connectionString);

        if (PostgresUri.IsMatch(connectionString))
        {
            return Create("PostgreSQL", () => new PostgresBackend(PostgresUri.Parse(connectionString)));
        }
        if (UriScheme().Match(connectionString) is { Success: true } uri)
        {
            throw new ArgumentException(
                $"Unsupported database URI scheme '{uri.Groups[1].Value}://'. Use postgres://, postgresql:// or a SQL Server connection string.");
        }
        return HasPostgresKey(connectionString)
            ? Create("PostgreSQL", () => new PostgresBackend(new(connectionString)))
            : Create("SQL Server", () => new SqlServerBackend(connectionString));
    }

    private static bool HasPostgresKey(string connectionString)
    {
        try
        {
            var keys = new DbConnectionStringBuilder { ConnectionString = connectionString };
            return PostgresOnlyKeys.Any(keys.ContainsKey);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static DbBackend Create(string database, Func<DbBackend> create)
    {
        try
        {
            return create();
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException)
        {
            // The driver's message is left out: with an unescaped password, the "unknown key" it quotes is part of it.
            throw new ArgumentException(
                $"Invalid {database} connection string (CNSTR). Quote special characters in values, or percent-encode them in a URI. " +
                "PostgreSQL is selected by a postgres:// URI or a Host, Port or Username key; anything else is SQL Server.");
        }
    }

    [GeneratedRegex(@"^\s*([a-z][a-z0-9+.-]*)://", RegexOptions.IgnoreCase)]
    private static partial Regex UriScheme();
}
