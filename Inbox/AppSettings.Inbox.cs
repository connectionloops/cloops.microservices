using CLOOPS.microservices;

public partial class BaseAppSettings
{
    /// <summary>
    /// Gets a value indicating whether <see cref="IInbox"/> can be used.
    /// </summary>
    public bool EnableInbox { get; init; } = EnvironmentVariable.ReadFlag("ENABLE_INBOX", false);

    /// <summary>
    /// Gets how many days <see cref="IInbox"/> remembers a message. Must exceed the longest redelivery and how long dead letters are kept.
    /// </summary>
    public int InboxRetentionDays { get; init; } = EnvironmentVariable.ReadNumber<ushort>("INBOX_RETENTION_DAYS", 14);
}
