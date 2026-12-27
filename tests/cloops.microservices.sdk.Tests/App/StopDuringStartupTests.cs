using System.Diagnostics;
using CLOOPS.microservices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenTelemetry;
using OpenTelemetry.Trace;
using Xunit;

namespace cloops.microservices.sdk.Tests;

/// <summary>RunAsync must return for a stop requested while services start, so the process exits with 0, and throw for every failure.</summary>
[Collection(AppCollection.Name)]
public class StopDuringStartupTests
{
    [Fact]
    public Task Stop_EndsCleanly() => RunAsync(new SlowStart(), stop: true);

    [Fact]
    public Task FailureWhileStopping_StillThrows() =>
        Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(new SlowStart { Failure = new InvalidOperationException("bad script") }, stop: true));

    [Fact]
    public Task CrashOfABackgroundService_StillThrows() =>
        Assert.ThrowsAnyAsync<Exception>(() => RunAsync(new SlowStart(), stop: false, new Crashes()));

    private static async Task RunAsync(SlowStart slow, bool stop, params IHostedService[] others)
    {
        using var environment = new TestEnvironment();
        environment.Set("NATS_URL", "");
        environment.Set("REST_PORT", "0");
        environment.Set("OTELENDPOINT", "http://127.0.0.1:1");
        var app = new App((_, _) => "");
        foreach (var service in others.Append(slow))
        {
            app.builder.Services.AddSingleton(service);
        }

        var ending = new Ending();
        app.builder.Services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddProcessor(ending));
        app.builder.Services.AddHostedService(_ => new DisposalProbe(ending));

        var run = app.RunAsync();
        await slow.Starting.Task.WaitAsync(TimeSpan.FromSeconds(10));
        if (stop)
        {
            app.host!.Lifetime.StopApplication();
        }

        try
        {
            await run.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            Assert.Equal(["telemetry shut down", "host disposed"], ending.Events);
        }
    }

    private sealed class Ending : BaseProcessor<Activity>
    {
        public List<string> Events { get; } = [];

        protected override bool OnShutdown(int timeoutMilliseconds)
        {
            Events.Add("telemetry shut down");
            return true;
        }
    }

    private sealed class DisposalProbe(Ending ending) : IHostedService, IDisposable
    {
        public Task StartAsync(CancellationToken ct) => Task.CompletedTask;

        public Task StopAsync(CancellationToken ct) => Task.CompletedTask;

        public void Dispose() => ending.Events.Add("host disposed");
    }

    private sealed class SlowStart : IHostedService
    {
        public TaskCompletionSource Starting { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Exception? Failure { get; init; }

        public async Task StartAsync(CancellationToken ct)
        {
            Starting.SetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            catch (OperationCanceledException) when (Failure is not null)
            {
                throw Failure;
            }
        }

        public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class Crashes : BackgroundService
    {
        protected override async Task ExecuteAsync(CancellationToken ct)
        {
            await Task.Delay(100, ct);
            throw new InvalidOperationException("crashed");
        }
    }
}
