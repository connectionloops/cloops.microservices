using CLOOPS.microservices;

public partial class BaseAppSettings
{
    /// <summary>
    /// Gets how long, in seconds, NATS consumers may finish running handlers at shutdown. The host's shutdown timeout is raised to fit.
    /// </summary>
    public int NatsDrainTimeoutSeconds { get; init; } =
        int.TryParse(Environment.GetEnvironmentVariable("NATS_DRAIN_TIMEOUT_SECONDS"), out var seconds) && seconds >= 0 ? seconds : 20;

    /// <summary>
    /// Gets how often the NATS client tries a failed JetStream <c>PublishAsync</c> again. <c>0</c> turns it off. A message without a <c>MsgId</c> is only sent again when there were no responders.
    /// </summary>
    public int NatsPublishMaxRetries { get; init; } = EnvironmentVariable.ReadNumber<ushort>("NATS_PUBLISH_MAX_RETRIES", 1);
}
