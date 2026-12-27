using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CLOOPS.microservices.Readyz;

/// <summary>Probes every <see cref="IReadinessCheck"/> in the background, so /readyz only reads memory.</summary>
internal sealed class ReadinessMonitor(
    IEnumerable<IReadinessCheck> checks,
    IHostApplicationLifetime lifetime,
    ILogger<ReadinessMonitor> logger) : BackgroundService
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(2);

    private readonly ReadinessProbe[] probes = [.. checks.Select(check => new ReadinessProbe(check, Timeout, logger))];

    public ReadinessStatus Status => lifetime.ApplicationStopping.IsCancellationRequested
        ? new(Reason: "shutting down", Degraded: null)
        : new(Failing(required: true), Failing(required: false));

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(probes.Select(probe => ProbeForeverAsync(probe, stoppingToken)));

    private static async Task ProbeForeverAsync(ReadinessProbe probe, CancellationToken ct)
    {
        while (true)
        {
            await probe.RunOnceAsync(ct).ConfigureAwait(false);

            // Jitter keeps pods from probing a dependency at the same moment.
            var interval = probe.Failing ? RetryInterval : Interval;
            await Task.Delay(interval * (0.8 + 0.4 * Random.Shared.NextDouble()), ct).ConfigureAwait(false);
        }
    }

    private string? Failing(bool required)
    {
        var failing = string.Join("; ", probes.Where(p => p.IsRequired == required && !p.Ready).Select(p => $"{p.Name} not ready"));
        return failing.Length == 0 ? null : failing;
    }
}

/// <summary>What /readyz answers. A null <paramref name="Reason"/> means ready.</summary>
internal sealed record ReadinessStatus(string? Reason, string? Degraded);
