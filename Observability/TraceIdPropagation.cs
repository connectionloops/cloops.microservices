using System.Diagnostics;

namespace CLOOPS.microservices;

/// <summary>
/// Keeps trace IDs flowing into logs, NATS headers and HTTP headers for work that OpenTelemetry does not record.
/// An <see cref="ActivitySource"/> creates nothing unless a listener asks for it; these record and export nothing.
/// </summary>
internal static class TraceIdPropagation
{
    /// <summary>For when OpenTelemetry is off: this service starts and samples its own traces.</summary>
    internal static ActivityListener Enable(params string[] sources) => Listen(sources, SampleNewTraces);

    /// <summary>For when OpenTelemetry is on: its sampler decides, and what it drops still gets IDs, marked unsampled.</summary>
    internal static ActivityListener EnableUnsampled(params string[] sources) =>
        Listen(sources, (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.PropagationData);

    private static ActivityListener Listen(string[] sources, SampleActivity<ActivityContext> sample)
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = source => sources.Contains(source.Name),
            Sample = sample
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }

    // New traces are marked sampled, else downstream services that do export would drop their part of the trace.
    private static ActivitySamplingResult SampleNewTraces(ref ActivityCreationOptions<ActivityContext> options)
    {
        var unsampledByCaller = options.Parent != default && !options.Parent.TraceFlags.HasFlag(ActivityTraceFlags.Recorded);
        return unsampledByCaller ? ActivitySamplingResult.PropagationData : ActivitySamplingResult.AllDataAndRecorded;
    }
}
