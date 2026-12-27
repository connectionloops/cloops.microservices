using Microsoft.Extensions.Logging;

namespace CLOOPS.microservices.Readyz;

/// <summary>Runs one check and remembers whether it is ready.</summary>
internal sealed class ReadinessProbe(IReadinessCheck check, TimeSpan timeout, ILogger logger)
{
    internal const int FailuresBeforeNotReady = 3;

    private Task<bool>? running;
    private int failures;
    private volatile bool ready;

    public string Name => check.Name;

    public bool IsRequired => check.IsRequired;

    /// <summary>False until the first success, then false only after several failures in a row.</summary>
    public bool Ready => ready;

    /// <summary>True when the last probe failed.</summary>
    public bool Failing => failures > 0;

    public async Task RunOnceAsync(CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);

        // A probe that ignored its timeout is awaited again instead of starting another one on top of it.
        if (running is null or { IsCompleted: true })
        {
            var token = limit.Token;
            running = Task.Run(() => check.IsReadyAsync(token));
        }

        try
        {
            Record(await running.WaitAsync(limit.Token).ConfigureAwait(false), error: "not ready");
        }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested)
            {
                Record(false, limit.IsCancellationRequested ? $"no answer within {timeout.TotalSeconds}s" : ex.Message);
            }
        }
    }

    private void Record(bool succeeded, string error)
    {
        if (succeeded)
        {
            if (!ready)
            {
                logger.LogInformation("✅ Readiness check {Check} is ready", Name);
            }

            failures = 0;
            ready = true;
            return;
        }

        // Say nothing more once the outage is known.
        if (failures == FailuresBeforeNotReady)
        {
            return;
        }

        failures++;
        ready &= failures < FailuresBeforeNotReady;
        logger.LogWarning(
            "⚠️ Readiness check {Check} failed ({Failures}/{Limit}): {Error}", Name, failures, FailuresBeforeNotReady, error);
    }
}
