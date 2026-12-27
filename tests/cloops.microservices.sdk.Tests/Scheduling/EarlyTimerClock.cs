namespace cloops.microservices.sdk.Tests;

/// <summary>A virtual clock whose timers fire a fraction early, as the real ones do on Linux.</summary>
internal sealed class EarlyTimerClock(DateTimeOffset start) : TimeProvider
{
    private static readonly TimeSpan Early = TimeSpan.FromMilliseconds(0.6);
    private long ticks = start.UtcTicks;

    private readonly TaskCompletionSource stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Timers due after this time never fire.</summary>
    public DateTimeOffset StopAt { get; init; } = DateTimeOffset.MaxValue;

    /// <summary>Completes when something waits for a time after <see cref="StopAt"/>.</summary>
    public Task Stopped => stopped.Task;

    /// <summary>Runs when a timer fires, after the clock has moved.</summary>
    public Action? OnTimer { get; set; }

    public DateTimeOffset Now => new(Volatile.Read(ref ticks), TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => Now;

    public void Advance(TimeSpan by) => Interlocked.Add(ref ticks, by.Ticks);

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        // The limit Task.Delay enforces on the system clock.
        ArgumentOutOfRangeException.ThrowIfGreaterThan(dueTime.TotalMilliseconds, uint.MaxValue - 1);
        var timer = new FiredTimer();
        if (dueTime > StopAt - Now)
        {
            stopped.TrySetResult();
            return timer;
        }

        ThreadPool.QueueUserWorkItem(_ =>
        {
            if (!timer.Disposed)
            {
                Advance(dueTime > Early ? dueTime - Early : dueTime);
                OnTimer?.Invoke();
                callback(state);
            }
        });
        return timer;
    }

    private sealed class FiredTimer : ITimer
    {
        public volatile bool Disposed;

        public bool Change(TimeSpan dueTime, TimeSpan period) => true;

        public void Dispose() => Disposed = true;

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
