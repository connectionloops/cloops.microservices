using CLOOPS.microservices;

public partial class BaseAppSettings
{
    /// <summary>
    /// Gets a value indicating whether <see cref="IOutbox"/> saves events and this pod publishes them.
    /// </summary>
    public bool EnableOutbox { get; init; } = EnvironmentVariable.ReadFlag("ENABLE_OUTBOX", false);
}
