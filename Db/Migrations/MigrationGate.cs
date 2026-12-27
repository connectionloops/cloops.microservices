namespace CLOOPS.microservices;

/// <summary>
/// Lets other startup work wait for migrations. <see cref="Completion"/> succeeds once they have been applied or
/// skipped, and faults if they failed.
/// </summary>
internal sealed class MigrationGate
{
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal Task Completion => _completion.Task;

    internal void Open() => _completion.TrySetResult();

    internal void Fail(Exception error) => _completion.TrySetException(error);
}
