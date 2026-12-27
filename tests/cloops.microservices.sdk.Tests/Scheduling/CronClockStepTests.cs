using CLOOPS.microservices;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace cloops.microservices.sdk.Tests;

/// <summary>A clock set back must not silence a job until it catches up again.</summary>
public class CronClockStepTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 12, 0, 30, TimeSpan.Zero);

    [Fact]
    public async Task LargeStepBackDuringARun_ContinuesOnTheNewTime()
    {
        var clock = new EarlyTimerClock(Start);

        var runs = await RunTwiceAsync(clock, afterFirstRun: () => clock.Advance(TimeSpan.FromHours(-1)));

        Assert.Equal(["12:01", "11:02"], runs);
    }

    [Fact]
    public async Task LargeStepBackWhileWaiting_ContinuesOnTheNewTime()
    {
        var clock = new EarlyTimerClock(Start);
        clock.OnTimer = () =>
        {
            clock.OnTimer = null;
            clock.Advance(TimeSpan.FromHours(-1));
        };

        var runs = await RunTwiceAsync(clock, afterFirstRun: () => { });

        Assert.Equal(["11:01", "11:02"], runs);
    }

    [Fact]
    public async Task SmallCorrection_DoesNotRepeatTheOccurrence()
    {
        var clock = new EarlyTimerClock(Start);

        var runs = await RunTwiceAsync(clock, afterFirstRun: () => clock.Advance(TimeSpan.FromSeconds(-2)));

        Assert.Equal(["12:01", "12:02"], runs);
    }

    private static async Task<List<string>> RunTwiceAsync(EarlyTimerClock clock, Action afterFirstRun)
    {
        var job = new Job(clock, afterFirstRun);
        await job.StartAsync(CancellationToken.None);
        await job.Done.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await job.StopAsync(CancellationToken.None);
        return job.Runs;
    }

    private sealed class Job : CronBackgroundService
    {
        private readonly EarlyTimerClock clock;
        private readonly Action afterFirstRun;

        public Job(EarlyTimerClock clock, Action afterFirstRun) : base("* * * * *", NullLogger<Job>.Instance)
        {
            (this.clock, this.afterFirstRun) = (clock, afterFirstRun);
            Clock = clock;
        }

        public TaskCompletionSource Done { get; } = new();

        public List<string> Runs { get; } = [];

        protected override Task RunAsync(CancellationToken ct)
        {
            Runs.Add(clock.Now.ToString("HH:mm"));
            if (Runs.Count == 2)
            {
                Done.SetResult();
                return Task.Delay(Timeout.Infinite, ct);
            }

            afterFirstRun();
            return Task.CompletedTask;
        }
    }
}
