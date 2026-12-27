using CLOOPS.microservices;
using CLOOPS.microservices.Readyz;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace cloops.microservices.sdk.Tests;

public class ReadinessProbeTests
{
    [Fact]
    public async Task NotReadyUntilFirstSuccess_ThenOnlyAfterThreeFailuresInARow()
    {
        var check = new FakeCheck();
        var probe = NewProbe(check);
        Assert.False(probe.Ready);

        await Run(probe, check, true);
        Assert.True(probe.Ready);

        await Run(probe, check, false, false, true, false, false);
        Assert.True(probe.Ready);

        await Run(probe, check, false);
        Assert.False(probe.Ready);

        await Run(probe, check, true, false);
        Assert.True(probe.Ready);
    }

    [Fact]
    public async Task ThrowingCheck_CountsAsFailure()
    {
        var check = new FakeCheck { Answer = _ => throw new InvalidOperationException("boom") };
        var probe = NewProbe(check);

        await probe.RunOnceAsync(CancellationToken.None);

        Assert.False(probe.Ready);
    }

    [Fact]
    public async Task HungCheck_IsNotStartedAgainUntilItReturns()
    {
        var hung = new TaskCompletionSource<bool>();
        var check = new FakeCheck { Answer = _ => hung.Task };
        var probe = NewProbe(check, timeoutMs: 20);

        for (var i = 0; i < 5; i++)
        {
            await probe.RunOnceAsync(CancellationToken.None);
        }

        Assert.Equal(1, check.Calls);
        Assert.False(probe.Ready);

        hung.SetResult(true);
        await probe.RunOnceAsync(CancellationToken.None);
        Assert.Equal(2, check.Calls);
        Assert.True(probe.Ready);
    }

    private static ReadinessProbe NewProbe(IReadinessCheck check, int timeoutMs = 5000) =>
        new(check, TimeSpan.FromMilliseconds(timeoutMs), NullLogger.Instance);

    private static async Task Run(ReadinessProbe probe, FakeCheck check, params bool[] answers)
    {
        foreach (var answer in answers)
        {
            check.Answer = _ => Task.FromResult(answer);
            await probe.RunOnceAsync(CancellationToken.None);
        }
    }
}

internal sealed class FakeCheck : IReadinessCheck
{
    public string Name { get; init; } = "fake";

    public bool IsRequired { get; init; } = true;

    public int Calls { get; private set; }

    public Func<CancellationToken, Task<bool>> Answer { get; set; } = _ => Task.FromResult(true);

    public Task<bool> IsReadyAsync(CancellationToken ct)
    {
        Calls++;
        return Answer(ct);
    }
}
