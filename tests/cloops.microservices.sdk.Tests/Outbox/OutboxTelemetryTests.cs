using System.Diagnostics;
using CLOOPS.microservices;
using cloops.microservices.sdk.Tests.Observability;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace cloops.microservices.sdk.Tests.Outbox;

[Collection(ObservabilityCollection.Name)]
public class OutboxTelemetryTests
{
    [NatsServerTheory]
    [OnSqlServer]
    [OnPostgres]
    public async Task PublishIsExportedInTheEnqueuersTrace_AndPollingIsNotExported(Server server)
    {
        await using var harness = await OutboxHarness.StartAsync(server);
        using var variables = new TestEnvironment();
        variables.Set("CNSTR", harness.ConnectionString);
        variables.Set("ENABLE_OUTBOX", "True");
        await using var app = await RunningApp.StartAsync(natsUrl: NatsServer.Url!);
        var outbox = app.Services.GetRequiredService<IOutbox>();

        ActivityTraceId trace;
        using (var caller = new Activity("caller") { ActivityTraceFlags = ActivityTraceFlags.Recorded }.Start())
        {
            trace = caller.TraceId;
            await harness.EnqueueAsync(outbox, ["traced"]);
        }
        var message = (await harness.ReceiveAsync<string>(1)).Single();
        await app.StopAsync();

        Assert.Contains(trace.ToString(), message.Headers!["traceparent"].ToString());
        Assert.Contains(app.Spans, span => span.TraceId == trace && span.OperationName == "outbox publish");
        Assert.Contains(app.Spans, span => span.TraceId == trace && span.Source.Name == "NATS.Net" && span.Kind == ActivityKind.Producer);
        Assert.DoesNotContain(app.Spans, span => span.TraceId != trace && span.TagObjects.Any(tag => $"{tag.Value}".Contains("cloops_outbox")));
    }
}
