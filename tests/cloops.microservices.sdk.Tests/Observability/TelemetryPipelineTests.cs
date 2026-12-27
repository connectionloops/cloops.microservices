using System.Diagnostics;
using CLOOPS.microservices;
using CLOOPS.NATS;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using NATS.Client.Core;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Xunit;

namespace cloops.microservices.sdk.Tests.Observability;

/// <summary>Runs a real <see cref="App"/> and reads what it would export from in-memory exporters.</summary>
[Collection(ObservabilityCollection.Name)]
public class TelemetryPipelineTests
{
    [Fact]
    public async Task Without_an_endpoint_no_telemetry_pipeline_exists()
    {
        await using var app = await RunningApp.StartAsync(otelEndpoint: "");

        Assert.Null(app.Services.GetService<TracerProvider>());
        Assert.Null(app.Services.GetService<MeterProvider>());
    }

    [Fact]
    public async Task Rest_calls_are_traced_and_measured_by_route_but_probes_are_not()
    {
        await using var app = await RunningApp.StartAsync();
        app.Host.MapGet("/orders/{id}", (string id) => id);

        await app.Http.GetStringAsync("/healthz");
        await app.Http.GetAsync("/readyz");
        await app.Http.GetStringAsync("/orders/42");
        await app.StopAsync();

        Assert.Equal(["GET /orders/{id}"], app.Spans.Where(s => s.Kind == ActivityKind.Server).Select(s => s.DisplayName));
        Assert.Equal(["/orders/{id}"], app.RoutesMeasured());
    }

    [Theory]
    [InlineData("always_off", 0)]
    [InlineData("always_on", 1)]
    public async Task Standard_sampler_variable_is_honoured(string sampler, int expectedSpans)
    {
        await using var app = await RunningApp.StartAsync(sampler: sampler);
        app.Host.MapGet("/ping", () => "pong");

        await app.Http.GetStringAsync("/ping");
        await app.StopAsync();

        Assert.Equal(expectedSpans, app.Spans.Count(s => s.Kind == ActivityKind.Server));
    }

    [NatsServerFact]
    public async Task Nats_publish_and_receive_join_the_callers_trace()
    {
        await using var app = await RunningApp.StartAsync(natsUrl: NatsServer.Url!);
        var nats = app.Services.GetRequiredService<ICloopsNatsClient>().Connection;
        var subject = $"obs.pipeline.{Guid.NewGuid():N}";
        var subscription = await nats.SubscribeCoreAsync<string>(subject);
        using var source = new ActivitySource(app.App.appSettings.AssemblyName);

        using (var caller = source.StartActivity("caller")!)
        {
            await nats.PublishAsync(subject, "hi");
            var message = await subscription.Msgs.ReadAsync();
            message.StartActivity("handle")!.Dispose();
            await app.StopAsync();

            var kinds = app.Spans.Where(s => s.Source.Name == "NATS.Net" && s.TraceId == caller.TraceId).Select(s => s.Kind);
            Assert.Contains(ActivityKind.Producer, kinds);
            Assert.Contains(ActivityKind.Internal, kinds);
        }
    }

    [NatsServerFact]
    public async Task Sampled_out_trace_travels_over_nats_but_is_not_exported()
    {
        await using var app = await RunningApp.StartAsync(natsUrl: NatsServer.Url!, sampler: "always_off");
        var nats = app.Services.GetRequiredService<ICloopsNatsClient>().Connection;
        var subject = $"obs.unsampled.{Guid.NewGuid():N}";
        var subscription = await nats.SubscribeCoreAsync<string>(subject);
        using var caller = new Activity("caller").Start();

        await nats.PublishAsync(subject, "hi");
        var message = await subscription.Msgs.ReadAsync();
        using (var handling = message.StartActivity("handle"))
        {
            Assert.Equal(caller.TraceId, handling!.TraceId);
        }

        await app.StopAsync();
        Assert.Empty(app.Spans);
    }

    [Theory]
    [InlineData("")]
    [InlineData("http://127.0.0.1:1")]
    public async Task Trace_id_listener_ends_with_the_app(string otelEndpoint)
    {
        await using var app = await RunningApp.StartAsync(otelEndpoint);
        using var source = new ActivitySource(app.App.appSettings.AssemblyName);

        Assert.True(source.HasListeners());
        await app.StopAsync();
        Assert.False(source.HasListeners());
    }

    [Fact]
    public async Task An_app_that_never_ran_does_not_make_another_export_sampled_out_spans()
    {
        await using (await RunningApp.StartAsync(otelEndpoint: ""))
        {
            _ = new App((_, _) => ""); // same environment: no endpoint
        }

        await using var app = await RunningApp.StartAsync(sampler: "always_off");
        using var source = new ActivitySource(app.App.appSettings.AssemblyName);
        source.StartActivity("sampled out")?.Dispose();
        await app.StopAsync();

        Assert.Empty(app.Spans);
    }
}
