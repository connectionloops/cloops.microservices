using GrowthBook;

namespace CLOOPS.microservices;

/// <summary>
/// Refuses an empty payload, so a GrowthBook mistake cannot switch every flag to its default.
/// Also drops null flags, which the SDK cannot evaluate.
/// </summary>
internal sealed class NonEmptyFeatures(IGrowthBookFeatureRefreshWorker inner) : IGrowthBookFeatureRefreshWorker
{
    public void Cancel() => inner.Cancel();

    /// <summary>Returns null, which the client treats as a failed refresh, when no usable flag is left.</summary>
    public async Task<IDictionary<string, Feature>> RefreshCacheFromApi(CancellationToken? cancellationToken = null)
    {
        var features = await inner.RefreshCacheFromApi(cancellationToken).ConfigureAwait(false);
        var usable = features?.Where(flag => flag.Value is not null).ToDictionary();
        return usable is { Count: > 0 } ? usable : null!;
    }
}
