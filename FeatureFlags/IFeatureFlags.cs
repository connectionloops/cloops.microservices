namespace CLOOPS.microservices;

/// <summary>
/// Reads feature flags. Evaluation is in-memory, thread-safe and never waits on the network.
/// </summary>
/// <remarks>
/// <c>attributes</c> describes who is asking, for targeting rules and rollouts: an object such as
/// <c>new { id = userId, tenantId }</c>, or a plain value, which is sent as <c>id</c>.
/// </remarks>
public interface IFeatureFlags
{
    /// <summary>
    /// Returns whether the flag is on. An unknown flag is off.
    /// </summary>
    /// <param name="key">The flag key.</param>
    /// <param name="attributes">Who is asking.</param>
    bool IsOn(string key, object? attributes = null);

    /// <summary>
    /// Returns the flag's value, or <paramref name="defaultValue"/> when the flag is unknown, null or cannot be converted to <typeparamref name="T"/>.
    /// </summary>
    /// <param name="key">The flag key.</param>
    /// <param name="defaultValue">The value to use when GrowthBook has none.</param>
    /// <param name="attributes">Who is asking.</param>
    T Get<T>(string key, T defaultValue, object? attributes = null);
}
