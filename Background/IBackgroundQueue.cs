namespace CLOOPS.microservices;

/// <summary>
/// Runs async functions in the background of this process, on named in-memory queues.
/// A queue is created on first use. Work is lost if the process dies; use JetStream when it must survive.
/// </summary>
public interface IBackgroundQueue
{
    /// <summary>
    /// Queues <paramref name="job"/>, waiting for space while the queue is full. Completes when the job is accepted, not when it has run.
    /// Inside a job, use <see cref="TryEnqueue"/> for the same queue: waiting for space in your own full queue never ends.
    /// </summary>
    /// <param name="queue">A fixed queue name such as "emails". Never build it from request data.</param>
    /// <param name="job">The function to run. Its token is cancelled when the shutdown window ends.</param>
    /// <param name="ct">Cancels the wait for space, not the job.</param>
    /// <exception cref="InvalidOperationException">The app is shutting down, or too many distinct queue names were used.</exception>
    ValueTask EnqueueAsync(string queue, Func<CancellationToken, Task> job, CancellationToken ct = default);

    /// <summary>
    /// Queues <paramref name="job"/> without waiting. Returns false when the queue is full or the app is shutting down.
    /// </summary>
    /// <param name="queue">A fixed queue name such as "emails". Never build it from request data.</param>
    /// <param name="job">The function to run. Its token is cancelled when the shutdown window ends.</param>
    /// <exception cref="InvalidOperationException">Too many distinct queue names were used.</exception>
    bool TryEnqueue(string queue, Func<CancellationToken, Task> job);
}
