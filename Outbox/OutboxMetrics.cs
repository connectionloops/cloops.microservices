using System.Diagnostics.Metrics;

namespace CLOOPS.microservices;

/// <summary>Outbox instruments on the shared "AppMetrics" meter.</summary>
internal sealed class OutboxMetrics
{
    private readonly Gauge<long> backlog;
    private readonly Gauge<long> oldestAge;

    public OutboxMetrics(IMeterFactory meters)
    {
        var meter = meters.Create("AppMetrics");
        backlog = meter.CreateGauge<long>("outbox_backlog", description: "Events waiting in the outbox");
        oldestAge = meter.CreateGauge<long>("outbox_oldest_age", "s", "Age of the oldest event in the outbox");
        Published = meter.CreateCounter<long>("outbox_published_total", description: "Outbox events stored by a stream");
        Failures = meter.CreateCounter<long>("outbox_failures_total", description: "Failed attempts to publish an outbox event");
    }

    internal Counter<long> Published { get; }
    internal Counter<long> Failures { get; }

    internal void Record(OutboxSize size)
    {
        backlog.Record(size.Backlog);
        oldestAge.Record(size.OldestAge);
    }
}

/// <summary>How much is waiting in the outbox.</summary>
internal sealed class OutboxSize
{
    public long Backlog { get; set; }
    public long OldestAge { get; set; }
}
