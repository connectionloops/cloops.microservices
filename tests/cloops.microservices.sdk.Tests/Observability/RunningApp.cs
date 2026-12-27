using System.Diagnostics;
using System.Reflection;
using CLOOPS.microservices;
using cloops.microservices.sdk.Tests.Startup;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace cloops.microservices.sdk.Tests.Observability;

/// <summary>An in-process <see cref="CLOOPS.microservices.App"/> with in-memory exporters added to its pipeline.</summary>
internal sealed class RunningApp : IAsyncDisposable
{
    private readonly TestApp app;
    private readonly List<Metric> metrics = [];

    internal App App => app.App;
    internal List<Activity> Spans { get; } = [];
    internal HttpClient Http => app.Http;
    internal WebApplication Host => App.host!;
    internal IServiceProvider Services => Host.Services;

    private RunningApp(string otelEndpoint, string natsUrl, string sampler)
    {
        app = new TestApp(
            Assembly.GetEntryAssembly()!,
            ("OTELENDPOINT", otelEndpoint),
            ("OTEL_TRACES_SAMPLER", sampler),
            ("NATS_URL", natsUrl));
        App.builder.Services.ConfigureOpenTelemetryTracerProvider(b => b.AddInMemoryExporter(Spans));
        App.builder.Services.ConfigureOpenTelemetryMeterProvider(b => b.AddInMemoryExporter(metrics));
    }

    internal static async Task<RunningApp> StartAsync(
        string otelEndpoint = "http://127.0.0.1:1", string natsUrl = "", string sampler = "")
    {
        var running = new RunningApp(otelEndpoint, natsUrl, sampler);
        await running.app.StartAsync();
        return running;
    }

    /// <summary>Request spans end after the response is sent, so read exports only once the host has stopped and flushed.</summary>
    internal Task StopAsync() => app.StopAsync();

    public ValueTask DisposeAsync() => app.DisposeAsync();

    internal IEnumerable<object?> RoutesMeasured()
    {
        foreach (var metric in metrics.Where(m => m.Name == "http.server.request.duration"))
        {
            foreach (ref readonly var point in metric.GetMetricPoints())
            {
                foreach (var tag in point.Tags)
                {
                    if (tag.Key == "http.route")
                    {
                        yield return tag.Value;
                    }
                }
            }
        }
    }
}
