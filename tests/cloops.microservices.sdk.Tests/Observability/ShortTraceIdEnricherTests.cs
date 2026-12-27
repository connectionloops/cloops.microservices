using System.Diagnostics;
using CLOOPS.microservices;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Xunit;

namespace cloops.microservices.sdk.Tests.Observability;

public class ShortTraceIdEnricherTests
{
    [Fact]
    public void Adds_the_first_eight_characters_only_inside_a_trace()
    {
        var sink = new ListSink();
        using var logger = new LoggerConfiguration().Enrich.With<ShortTraceIdEnricher>().WriteTo.Sink(sink).CreateLogger();

        Activity.Current = null;
        logger.Information("outside");
        using var activity = new Activity("work").Start();
        logger.Information("inside");

        Assert.False(sink.Events[0].Properties.ContainsKey("Trace"));
        var expected = " " + activity.TraceId.ToHexString()[..8];
        Assert.Equal(expected, ((ScalarValue)sink.Events[1].Properties["Trace"]).Value);
    }

    private sealed class ListSink : ILogEventSink
    {
        internal List<LogEvent> Events { get; } = [];

        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }
}
