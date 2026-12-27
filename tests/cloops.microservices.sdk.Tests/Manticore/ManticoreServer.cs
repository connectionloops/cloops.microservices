using CLOOPS.microservices;
using Xunit;

namespace cloops.microservices.sdk.Tests;

/// <summary>
/// The Manticore the integration tests run against. Start one and export its URL:
/// <code>
/// docker compose -f tests/compose.yml up --detach --wait manticore
/// export CLOOPS_TEST_MANTICORE_URL=http://127.0.0.1:19308
/// </code>
/// </summary>
internal static class ManticoreServer
{
    internal const string UrlVariable = "CLOOPS_TEST_MANTICORE_URL";

    private static readonly Lazy<string?> unavailableReason = new(Probe);

    /// <summary>Null when a server answered, otherwise the reason the tests were skipped.</summary>
    internal static string? UnavailableReason => unavailableReason.Value;

    internal static Manticore Connect() => new(new SingleClientFactory(new HttpClientHandler(), Url!));

    private static string? Url => Environment.GetEnvironmentVariable(UrlVariable);

    private static string? Probe()
    {
        if (string.IsNullOrEmpty(Url)) return $"{UrlVariable} is not set.";
        try
        {
            Task.Run(() => Connect().ExecuteAsync($"SHOW TABLES")).Wait();
            return null;
        }
        catch (AggregateException ex)
        {
            return $"No Manticore answered at {UrlVariable}. {ex.InnerException!.Message}";
        }
    }
}

/// <summary>Hands out clients over one handler, as the real factory does.</summary>
internal sealed class SingleClientFactory(HttpMessageHandler handler, string url = "http://manticore.test") : IHttpClientFactory
{
    internal TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(30);

    public HttpClient CreateClient(string name)
        => new(handler, disposeHandler: false) { BaseAddress = new Uri(url), Timeout = Timeout };
}

/// <summary>A fact that skips when no Manticore is reachable.</summary>
public sealed class ManticoreFactAttribute : FactAttribute
{
    /// <summary>Creates the attribute.</summary>
    public ManticoreFactAttribute() => Skip = ManticoreServer.UnavailableReason;
}
