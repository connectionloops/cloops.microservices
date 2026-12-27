namespace CLOOPS.microservices;

/// <summary>The inbox's SQL for one database.</summary>
/// <param name="CreateTable">Creates the table and its index as one atomic step. Also printed in docs/outbox.md.</param>
/// <param name="TryInsert">Inserts a message and returns whether it was new. Waits for a transaction that is inserting the same one.</param>
/// <param name="DeleteOld">Deletes at most <c>@count</c> entries older than <c>@days</c>.</param>
internal sealed record InboxSql(string CreateTable, string TryInsert, string DeleteOld)
{
    internal const string Table = "cloops_inbox";

    internal static InboxSql For(DbBackend backend) => backend is PostgresBackend ? postgres : sqlServer;

    private static readonly InboxSql sqlServer = new(
        // The binary collation keeps IDs that differ only in case apart.
        CreateTable: """
            CREATE TABLE cloops_inbox
            (
                consumer   nvarchar(250) COLLATE Latin1_General_100_BIN2 NOT NULL,
                message_id nvarchar(600) COLLATE Latin1_General_100_BIN2 NOT NULL,
                handled_at datetime2(3) NOT NULL CONSTRAINT df_cloops_inbox_handled_at DEFAULT SYSUTCDATETIME(),
                CONSTRAINT pk_cloops_inbox PRIMARY KEY NONCLUSTERED (consumer, message_id),
                INDEX ix_cloops_inbox_handled_at CLUSTERED (handled_at)
            );
            """,
        // A plain insert, because checking first needs range locks, which would block other messages. XACT_ABORT would
        // doom the caller's transaction on a duplicate.
        TryInsert: """
            SET XACT_ABORT OFF;
            BEGIN TRY
                INSERT INTO cloops_inbox (consumer, message_id) VALUES (@consumer, @messageId);
                SELECT CAST(1 AS bit);
            END TRY
            BEGIN CATCH
                IF ERROR_NUMBER() NOT IN (2601, 2627) THROW;
                SELECT CAST(0 AS bit);
            END CATCH
            """,
        // READPAST fails in a pooled connection that kept another isolation level, unless READCOMMITTEDLOCK is there too.
        DeleteOld: """
            DELETE TOP (@count) FROM cloops_inbox WITH (READCOMMITTEDLOCK, READPAST, ROWLOCK)
            WHERE handled_at < DATEADD(day, -@days, SYSUTCDATETIME());
            """);

    private static readonly InboxSql postgres = new(
        CreateTable: """
            CREATE TABLE cloops_inbox
            (
                consumer   text        NOT NULL,
                message_id text        NOT NULL,
                handled_at timestamptz NOT NULL DEFAULT now(),
                PRIMARY KEY (consumer, message_id)
            );
            CREATE INDEX ix_cloops_inbox_handled_at ON cloops_inbox (handled_at);
            """,
        TryInsert: """
            WITH added AS (INSERT INTO cloops_inbox (consumer, message_id) VALUES (@consumer, @messageId) ON CONFLICT DO NOTHING RETURNING 1)
            SELECT EXISTS (SELECT 1 FROM added)
            """,
        DeleteOld: """
            DELETE FROM cloops_inbox WHERE ctid = ANY(ARRAY(
                SELECT ctid FROM cloops_inbox WHERE handled_at < now() - make_interval(days => @days)
                LIMIT @count FOR UPDATE SKIP LOCKED))
            """);
}
