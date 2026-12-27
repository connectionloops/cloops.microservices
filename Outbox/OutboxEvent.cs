namespace CLOOPS.microservices;

/// <summary>One row of the outbox table.</summary>
internal sealed class OutboxEvent
{
    public long Id { get; set; }
    public Guid MessageId { get; set; }
    public string Subject { get; set; } = "";
    public byte[] Payload { get; set; } = [];
    public string? Traceparent { get; set; }

    /// <summary>Why this attempt failed, or null when a stream has the event.</summary>
    internal string? Error { get; set; }

    /// <summary>The error is that nobody answered, so trying again soon may work.</summary>
    internal bool Unanswered { get; set; }
}
