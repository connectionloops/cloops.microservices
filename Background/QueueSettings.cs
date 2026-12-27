namespace CLOOPS.microservices;

/// <summary>Limits of one queue. The default is one job at a time, in order.</summary>
internal sealed record QueueSettings(
    int Concurrency = QueueSettings.DefaultConcurrency,
    int Capacity = QueueSettings.DefaultCapacity)
{
    public const int DefaultConcurrency = 1;
    public const int DefaultCapacity = 1000;

    public static readonly QueueSettings Default = new();
}
