using Xunit;

namespace cloops.microservices.sdk.Tests.Observability;

/// <summary>One trace ID follows a request across two real service processes.</summary>
[Collection(ObservabilityCollection.Name)]
public class TraceCorrelationTests
{
    private const string UnreachableCollector = "http://127.0.0.1:1";

    [NatsServerTheory]
    [InlineData("", "", "01")]
    [InlineData(UnreachableCollector, "", "01")]
    [InlineData(UnreachableCollector, "always_off", "01")]
    [InlineData(UnreachableCollector, "traceidratio", "01")] // this trace ID falls outside the 10%
    [InlineData(UnreachableCollector, "parentbased_traceidratio", "00")]
    public async Task Rest_call_in_A_and_nats_request_to_B_log_the_same_trace_id(
        string otelEndpoint, string sampler, string callerFlags)
    {
        using var a = new ServiceProcess(consumers: false, otelEndpoint, sampler);
        using var b = new ServiceProcess(consumers: true, otelEndpoint, sampler);
        await a.WaitForLogAsync("NATS connected");
        await b.WaitForLogAsync("Subscribed to");

        const string callerTraceId = "4bf92f3577b34da6a3ce929d0e0e4736";
        using var http = new HttpClient();
        http.DefaultRequestHeaders.Add("traceparent", $"00-{callerTraceId}-00f067aa0ba902b7-{callerFlags}");
        var reply = await http.GetStringAsync($"{await a.UrlAsync()}/greetings/bob");

        Assert.Equal("hello bob", reply);
        Assert.Equal(callerTraceId, await a.TraceIdOfAsync("service A handling REST"));
        Assert.Equal(callerTraceId, await b.TraceIdOfAsync("service B handling NATS"));
        Assert.NotNull(await b.TraceIdOfAsync("background work"));
    }
}
