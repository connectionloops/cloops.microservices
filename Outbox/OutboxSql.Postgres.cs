namespace CLOOPS.microservices;

internal sealed partial record OutboxSql
{
    // The first half of the lock key is arbitrary but fixed: "clob" in ASCII. The second is the table, because services may
    // have one each, in their own schema.
    private static readonly OutboxSql postgres = new(
        CreateTable: """
            CREATE TABLE cloops_outbox
            (
                id          bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                message_id  uuid        NOT NULL,
                subject     text        NOT NULL,
                payload     bytea       NOT NULL,
                traceparent text        NULL,
                created_at  timestamptz NOT NULL DEFAULT now(),
                due_at      timestamptz NOT NULL DEFAULT 'epoch',
                attempts    int         NOT NULL DEFAULT 0,
                last_error  text        NULL
            );
            CREATE INDEX ix_cloops_outbox_due_at ON cloops_outbox (due_at, id);
            """,
        TryLock: "SELECT pg_try_advisory_xact_lock(x'636c6f62'::int, 'cloops_outbox'::regclass::oid::int)",
        Read: """
            SELECT id, message_id, subject, payload, traceparent
            FROM cloops_outbox
            WHERE due_at <= now()
            ORDER BY due_at, id
            LIMIT @count
            """,
        Delete: """
            DELETE FROM cloops_outbox
            WHERE id IN (SELECT value::bigint FROM json_array_elements_text(@ids::json))
            """,
        Defer: """
            UPDATE cloops_outbox
            SET attempts = attempts + 1,
                last_error = @error,
                due_at = statement_timestamp() + make_interval(secs => CASE WHEN attempts < 8 THEN power(2, attempts) ELSE 300 END)
            WHERE id IN (SELECT value::bigint FROM json_array_elements_text(@ids::json))
            """,
        Measure: """
            SELECT (SELECT count(*) FROM cloops_outbox) AS backlog,
                   (SELECT extract(epoch FROM now() - created_at)::bigint FROM cloops_outbox ORDER BY id LIMIT 1) AS oldest_age
            """);
}
