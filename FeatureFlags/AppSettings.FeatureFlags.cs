public partial class BaseAppSettings
{
    /// <summary>
    /// Gets the GrowthBook SDK connection key. Feature flags are on when it is set.
    /// </summary>
    public string GrowthBookClientKey { get; init; } = Environment.GetEnvironmentVariable("GROWTHBOOK_CLIENT_KEY") ?? "";

    /// <summary>
    /// Gets the GrowthBook proxy URL. Defaults to the Connection Loops proxy.
    /// </summary>
    public string GrowthBookApiHost { get; init; } = Environment.GetEnvironmentVariable("GROWTHBOOK_API_HOST") ?? "https://gb-proxy.ccnp.cloops.in";
}
