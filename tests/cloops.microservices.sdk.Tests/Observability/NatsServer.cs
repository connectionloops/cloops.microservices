using Xunit;

namespace cloops.microservices.sdk.Tests.Observability;

/// <summary>
/// The disposable NATS server named by <c>CLOOPS_TEST_NATS_URL</c>, e.g. from
/// <c>docker run -d -p 127.0.0.1::4222 nats:2.14 -js</c>.
/// </summary>
internal static class NatsServer
{
    internal static string? Url => Environment.GetEnvironmentVariable("CLOOPS_TEST_NATS_URL");

    internal static string? SkipReason =>
        string.IsNullOrEmpty(Url) ? "Set CLOOPS_TEST_NATS_URL to a disposable nats:2.14 server." : null;
}

/// <summary>A fact that is skipped when no NATS server is configured.</summary>
public sealed class NatsServerFactAttribute : FactAttribute
{
    /// <summary>Creates the attribute.</summary>
    public NatsServerFactAttribute() => Skip = NatsServer.SkipReason;
}

/// <summary>A theory that is skipped when no NATS server is configured.</summary>
public sealed class NatsServerTheoryAttribute : TheoryAttribute
{
    /// <summary>Creates the attribute.</summary>
    public NatsServerTheoryAttribute() => Skip = NatsServer.SkipReason;
}
