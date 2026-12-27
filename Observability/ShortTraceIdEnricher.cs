using Serilog.Core;
using Serilog.Events;

namespace CLOOPS.microservices;

/// <summary>Adds the first 8 characters of the trace ID, for the development console.</summary>
internal sealed class ShortTraceIdEnricher : ILogEventEnricher
{
    /// <inheritdoc />
    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        if (logEvent.TraceId is { } traceId)
        {
            logEvent.AddPropertyIfAbsent(new LogEventProperty("Trace", new ScalarValue($" {traceId.ToHexString()[..8]}")));
        }
    }
}
