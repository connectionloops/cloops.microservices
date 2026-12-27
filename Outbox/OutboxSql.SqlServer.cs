namespace CLOOPS.microservices;

internal sealed partial record OutboxSql
{
    // New events all have the same due_at, so the index yields them in id order, before any retry.
    // Without ROWLOCK, READPAST could skip a whole page because of one uncommitted row on it. Without LOOP, a small
    // table is scanned instead of seeked, and the scan waits for uncommitted rows.
    private static readonly OutboxSql sqlServer = new(
        CreateTable: """
            CREATE TABLE cloops_outbox
            (
                id          bigint IDENTITY  NOT NULL CONSTRAINT pk_cloops_outbox PRIMARY KEY,
                message_id  uniqueidentifier NOT NULL,
                subject     nvarchar(500)    NOT NULL,
                payload     varbinary(max)   NOT NULL,
                traceparent varchar(55)      NULL,
                created_at  datetime2(3)     NOT NULL CONSTRAINT df_cloops_outbox_created_at DEFAULT SYSUTCDATETIME(),
                due_at      datetime2(3)     NOT NULL CONSTRAINT df_cloops_outbox_due_at DEFAULT '19700101',
                attempts    int              NOT NULL CONSTRAINT df_cloops_outbox_attempts DEFAULT 0,
                last_error  nvarchar(1000)   NULL,
                INDEX ix_cloops_outbox_due_at (due_at, id)
            );
            """,
        // With the table's ID, because services may have one each, in their own schema.
        TryLock: """
            DECLARE @result int, @resource nvarchar(255) = CONCAT(N'cloops.microservices:outbox:', OBJECT_ID(N'cloops_outbox'));
            EXEC @result = sp_getapplock @Resource = @resource, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 0;
            SELECT CAST(IIF(@result >= 0, 1, 0) AS bit);
            """,
        // The scan can pass an uncommitted row just before it commits, then meet one that was saved after that commit.
        // @last leaves such newcomers for the next batch, which keeps the order.
        Read: """
            DECLARE @last bigint = (SELECT MAX(id) FROM cloops_outbox WITH (NOLOCK));
            SELECT TOP (@count) id, message_id, subject, payload, traceparent
            FROM cloops_outbox WITH (READCOMMITTEDLOCK, READPAST, ROWLOCK)
            WHERE due_at <= SYSUTCDATETIME() AND id <= @last
            ORDER BY due_at, id;
            """,
        Delete: """
            DELETE event
            FROM OPENJSON(@ids) WITH (id bigint '$') sent
            INNER LOOP JOIN cloops_outbox event WITH (ROWLOCK) ON event.id = sent.id;
            """,
        Defer: """
            UPDATE event
            SET attempts = attempts + 1,
                last_error = @error,
                due_at = DATEADD(second, CASE WHEN attempts < 8 THEN POWER(2, attempts) ELSE 300 END, SYSUTCDATETIME())
            FROM OPENJSON(@ids) WITH (id bigint '$') failed
            INNER LOOP JOIN cloops_outbox event WITH (ROWLOCK) ON event.id = failed.id;
            """,
        // NOLOCK: a gauge may be slightly off, but must never wait for the app's transactions.
        Measure: """
            SELECT (SELECT COUNT_BIG(*) FROM cloops_outbox WITH (NOLOCK)) AS backlog,
                   (SELECT TOP (1) DATEDIFF_BIG(second, created_at, SYSUTCDATETIME()) FROM cloops_outbox WITH (NOLOCK) ORDER BY id) AS oldest_age;
            """);
}
