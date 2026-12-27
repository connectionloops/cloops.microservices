using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using CLOOPS.microservices;
using Microsoft.Extensions.DependencyInjection;

namespace cloops.microservices.sdk.Tests.Outbox;

/// <summary>Outbox metrics of its own meter factory, and what was recorded on them.</summary>
internal sealed class SentCounter : IDisposable
{
    private readonly ServiceProvider services = new ServiceCollection().AddMetrics().BuildServiceProvider();
    private readonly MeterListener listener = new();
    private readonly ConcurrentDictionary<string, long> last = new();
    private long published;

    internal SentCounter()
    {
        var factory = services.GetRequiredService<IMeterFactory>();
        listener.InstrumentPublished = (instrument, self) =>
        {
            if (ReferenceEquals(instrument.Meter.Scope, factory))
            {
                self.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, _, _) =>
        {
            last[instrument.Name] = value;
            if (instrument.Name == "outbox_published_total")
            {
                Interlocked.Add(ref published, value);
            }
        });
        listener.Start();
        Metrics = new OutboxMetrics(factory);
    }

    internal OutboxMetrics Metrics { get; }
    internal long Published => Interlocked.Read(ref published);
    internal long? Last(string instrument) => last.TryGetValue(instrument, out var value) ? value : null;

    public void Dispose()
    {
        listener.Dispose();
        services.Dispose();
    }
}
