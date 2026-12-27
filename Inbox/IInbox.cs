using NATS.Client.Core;

namespace CLOOPS.microservices;

/// <summary>
/// Remembers which messages were handled, in the same database transaction as the work, so a second delivery does nothing.
/// Turn it on with <c>ENABLE_INBOX=True</c>.
/// </summary>
public interface IInbox
{
    /// <summary>
    /// Records a JetStream message for the consumer that received it. Returns false if it was already handled: skip the work and ack.
    /// </summary>
    /// <remarks>
    /// If another delivery is being handled right now, this waits for its transaction. A rollback forgets the message.
    /// The message is identified by its subject and <c>GetStableId()</c>, which survive redelivery and dead-letter replay.
    /// </remarks>
    /// <typeparam name="T">The payload type.</typeparam>
    /// <param name="transaction">The open transaction that also does the work.</param>
    /// <param name="message">The message as the handler received it.</param>
    /// <param name="cancellationToken">Cancels the insert.</param>
    /// <exception cref="ArgumentException">The message did not come from a JetStream consumer.</exception>
    /// <exception cref="InvalidOperationException">The inbox is off.</exception>
    Task<bool> TryRecordAsync<T>(IDBTransaction transaction, NatsMsg<T> message, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records any other kind of message, such as a webhook. Returns false if this consumer already handled this ID.
    /// </summary>
    /// <param name="transaction">The open transaction that also does the work.</param>
    /// <param name="consumer">Who handles it, up to 250 characters. Each consumer handles a message once.</param>
    /// <param name="messageId">The sender's ID, up to 600 characters. The same on every delivery, and never reused.</param>
    /// <param name="cancellationToken">Cancels the insert.</param>
    /// <exception cref="ArgumentException">The consumer or ID is empty or ends in a space.</exception>
    /// <exception cref="InvalidOperationException">The inbox is off.</exception>
    Task<bool> TryRecordAsync(IDBTransaction transaction, string consumer, string messageId, CancellationToken cancellationToken = default);
}

/// <summary>What <see cref="IInbox"/> is when ENABLE_INBOX is not set.</summary>
internal sealed class InboxOff : IInbox
{
    public Task<bool> TryRecordAsync<T>(IDBTransaction transaction, NatsMsg<T> message, CancellationToken cancellationToken) => throw Off();

    public Task<bool> TryRecordAsync(IDBTransaction transaction, string consumer, string messageId, CancellationToken cancellationToken) => throw Off();

    private static InvalidOperationException Off() => new("The inbox is off. Set ENABLE_INBOX=True.");
}
