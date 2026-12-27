using CLOOPS.NATS;
using NATS.Client.Core;
using NATS.Client.JetStream;

namespace CLOOPS.microservices;

/// <summary>Records handled messages in the inbox table, whose primary key decides who was first.</summary>
internal sealed class Inbox(InboxSql sql) : IInbox
{
    public Task<bool> TryRecordAsync<T>(IDBTransaction transaction, NatsMsg<T> message, CancellationToken cancellationToken = default)
    {
        // The context is only used to ack, which is not done here.
        if (new NatsJSMsg<T>(message, null!).Metadata is not { } delivery || message.GetStableId() is not { } id)
        {
            throw new ArgumentException("Not a JetStream message, so it has no consumer or stable ID. Pass them yourself.", nameof(message));
        }

        // With the subject, because publishers may use one ID, such as an order number, for events on different subjects.
        // The subject comes last because an ID may end in a space, which SQL Server ignores in comparisons.
        return TryRecordAsync(transaction, $"{delivery.Stream}/{delivery.Consumer}", $"{id} {message.Subject}", cancellationToken);
    }

    public Task<bool> TryRecordAsync(IDBTransaction transaction, string consumer, string messageId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentException.ThrowIfNullOrWhiteSpace(consumer);
        ArgumentException.ThrowIfNullOrWhiteSpace(messageId);
        if (consumer.EndsWith(' ') || messageId.EndsWith(' '))
        {
            throw new ArgumentException("The consumer and message ID cannot end in a space: SQL Server treats 'a' and 'a ' as the same.");
        }

        return transaction.ExecuteScalarAsync<bool>(
            sql.TryInsert, DB.pars(("@consumer", consumer), ("@messageId", messageId)), cancellationToken: cancellationToken);
    }
}
