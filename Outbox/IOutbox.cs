namespace CLOOPS.microservices;

/// <summary>
/// Saves events in the same database transaction as your data; a background job then publishes them to JetStream.
/// Turn it on with <c>ENABLE_OUTBOX=True</c>.
/// </summary>
public interface IOutbox
{
    /// <summary>
    /// Saves an event inside an open transaction. Commit means it will be published, at least once; rollback means it never is.
    /// </summary>
    /// <typeparam name="T">The payload type.</typeparam>
    /// <param name="transaction">The open transaction that also saves your data.</param>
    /// <param name="subject">A subject that a stream captures.</param>
    /// <param name="payload">The payload, serialized now and exactly as the NATS client would.</param>
    /// <param name="cancellationToken">Cancels the insert.</param>
    /// <exception cref="ArgumentException">The subject is empty, longer than 500 characters, or contains whitespace or a wildcard.</exception>
    /// <exception cref="InvalidOperationException">The outbox is off.</exception>
    Task EnqueueAsync<T>(IDBTransaction transaction, string subject, T payload, CancellationToken cancellationToken = default);
}

/// <summary>What <see cref="IOutbox"/> is when ENABLE_OUTBOX is not set.</summary>
internal sealed class OutboxOff : IOutbox
{
    public Task EnqueueAsync<T>(IDBTransaction transaction, string subject, T payload, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("The outbox is off, so this event would never be published. Set ENABLE_OUTBOX=True.");
}
