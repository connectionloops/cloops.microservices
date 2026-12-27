using System.Diagnostics.Metrics;

namespace CLOOPS.microservices;

/// <summary>Cache instruments on the shared "AppMetrics" meter, tagged by cache name only.</summary>
internal static class CacheMetrics
{
    private static readonly Meter Meter = new("AppMetrics");

    internal static readonly Counter<long> Requests = Meter.CreateCounter<long>(
        "cache_requests_total", description: "Cache reads");

    internal static readonly Counter<long> Misses = Meter.CreateCounter<long>(
        "cache_misses_total", description: "Cache reads that hydrated from the source of truth");

    internal static readonly Histogram<double> RefreshDuration = Meter.CreateHistogram<double>(
        "cache_refresh", "ms", "Time taken by a bulk refresh");

    internal static readonly Counter<long> RefreshFailures = Meter.CreateCounter<long>(
        "cache_refresh_failures_total", description: "Bulk refreshes that failed or left entries unwritten");

    internal static readonly Gauge<int> RefreshEntries = Meter.CreateGauge<int>(
        "cache_refresh_entries", description: "Entries returned by the last bulk refresh");
}
