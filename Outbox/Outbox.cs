using System.Buffers;
using System.Diagnostics;
using CLOOPS.NATS;

namespace CLOOPS.microservices;

/// <summary>Writes events to the outbox table and wakes this pod's dispatcher when their transaction commits.</summary>
internal sealed class Outbox(ICloopsNatsClient nats) : IOutbox
{
    private const string InsertSql =
        "INSERT INTO cloops_outbox (message_id, subject, payload, traceparent) VALUES (@messageId, @subject, @payload, @traceparent)";

    private static readonly SearchValues<char> notInSubjects = SearchValues.Create(" \t\r\n*>");

    // The column's length on SQL Server. Far longer ones break the NATS connection on every attempt.
    private const int MaxSubjectLength = 500;

    private readonly SemaphoreSlim commits = new(0);

    public async Task EnqueueAsync<T>(IDBTransaction transaction, string subject, T payload, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentException.ThrowIfNullOrEmpty(subject);
        if (subject.AsSpan().ContainsAny(notInSubjects))
        {
            throw new ArgumentException($"Cannot publish to '{subject}': a subject has no whitespace or wildcards.", nameof(subject));
        }

        if (subject.Length > MaxSubjectLength)
        {
            throw new ArgumentException($"The subject has {subject.Length} characters; at most {MaxSubjectLength} are allowed.", nameof(subject));
        }

        await transaction.ExecuteNonQueryAsync(InsertSql, DB.pars(
            ("@messageId", Guid.CreateVersion7()),
            ("@subject", subject),
            ("@payload", Serialize(payload)),
            ("@traceparent", Activity.Current is { IdFormat: ActivityIdFormat.W3C } activity ? activity.Id : null)), cancellationToken: cancellationToken);

        // Any other implementation still works: the dispatcher polls too.
        if (transaction is DBTransaction own)
        {
            own.Committed = Wake;
        }
    }

    /// <summary>Waits until a transaction with events commits in this pod, or the time is up.</summary>
    internal Task WaitForCommitAsync(TimeSpan timeout, CancellationToken cancellationToken) => commits.WaitAsync(timeout, cancellationToken);

    private void Wake()
    {
        // One pending wake-up covers every commit before it. A race here only costs an extra look at the table.
        if (commits.CurrentCount == 0)
        {
            commits.Release();
        }
    }

    private byte[] Serialize<T>(T payload)
    {
        var buffer = new ArrayBufferWriter<byte>();
        nats.Connection.Opts.SerializerRegistry.GetSerializer<T>().Serialize(buffer, payload);
        return buffer.WrittenSpan.ToArray();
    }
}
