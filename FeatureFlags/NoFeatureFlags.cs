namespace CLOOPS.microservices;

/// <summary>
/// Used when GrowthBook is not configured: every flag has its default.
/// </summary>
internal sealed class NoFeatureFlags : IFeatureFlags
{
    public bool IsOn(string key, object? attributes = null) => false;

    public T Get<T>(string key, T defaultValue, object? attributes = null) => defaultValue;
}
