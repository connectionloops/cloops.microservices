namespace CLOOPS.microservices;

/// <summary>The outbox's SQL for one database.</summary>
/// <param name="CreateTable">Creates the table and its index as one atomic step. Also printed in docs/outbox.md.</param>
/// <param name="TryLock">Tries to become the only dispatcher until the transaction ends. Never waits.</param>
/// <param name="Read">The next <c>@count</c> due events, skipping uncommitted ones instead of waiting for them.</param>
/// <param name="Delete">Removes the events in the JSON array <c>@ids</c>.</param>
/// <param name="Defer">
/// Records a failed attempt. The next one waits a second, doubling up to 5 minutes, and lets other events go first.
/// </param>
/// <param name="Measure">Counts the events and the age of the oldest in seconds.</param>
internal sealed partial record OutboxSql(string CreateTable, string TryLock, string Read, string Delete, string Defer, string Measure)
{
    internal const string Table = "cloops_outbox";

    internal static OutboxSql For(DbBackend backend) => backend is PostgresBackend ? postgres : sqlServer;
}
