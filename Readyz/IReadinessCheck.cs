namespace CLOOPS.microservices;

/// <summary>
/// A dependency /readyz reports on. Implement it in your app and the SDK finds it and probes it in the background.
/// </summary>
public interface IReadinessCheck
{
    /// <summary>Short name shown in the public /readyz response, such as "vendor-api".</summary>
    string Name { get; }

    /// <summary>When false, a failure is reported as degraded and the pod keeps receiving traffic.</summary>
    bool IsRequired => true;

    /// <summary>Returns true when the dependency is usable. Throwing counts as a failure.</summary>
    /// <param name="ct">Cancelled when the probe times out or the app stops.</param>
    Task<bool> IsReadyAsync(CancellationToken ct);
}
