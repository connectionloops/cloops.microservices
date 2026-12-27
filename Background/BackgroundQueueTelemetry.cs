using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Logging;

namespace CLOOPS.microservices;

/// <summary>The logger, trace source and metrics shared by all queues.</summary>
internal sealed class BackgroundQueueTelemetry
{
    private readonly Meter meter;

    public BackgroundQueueTelemetry(ILogger<BackgroundQueue> logger, BaseAppSettings appSettings, IMeterFactory meters)
    {
        Logger = logger;
        Source = new ActivitySource(appSettings.AssemblyName);
        meter = meters.Create("AppMetrics");
        Duration = meter.CreateHistogram<double>(
            "background_queue_job", "ms", "Time taken to run a background queue job. Labels: queue");
        Failures = meter.CreateCounter<long>(
            "background_queue_failures", description: "Background queue jobs that threw. Labels: queue");
    }

    public ILogger Logger { get; }
    public ActivitySource Source { get; }
    public Histogram<double> Duration { get; }
    public Counter<long> Failures { get; }

    public void ObserveDepth(Func<IEnumerable<Measurement<int>>> read) => meter.CreateObservableGauge(
        "background_queue_depth", read, description: "Jobs waiting in a background queue. Labels: queue");
}
