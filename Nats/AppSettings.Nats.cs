public partial class BaseAppSettings
{
    /// <summary>
    /// Gets how long, in seconds, NATS consumers may finish running handlers at shutdown. The host's shutdown timeout is raised to fit.
    /// </summary>
    public int NatsDrainTimeoutSeconds { get; init; } =
        int.TryParse(Environment.GetEnvironmentVariable("NATS_DRAIN_TIMEOUT_SECONDS"), out var seconds) && seconds >= 0 ? seconds : 20;
}
