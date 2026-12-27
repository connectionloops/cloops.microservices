using Xunit;

namespace cloops.microservices.sdk.Tests.Observability;

/// <summary>These tests set process-wide environment variables and activity listeners, so nothing runs beside them.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public class ObservabilityCollection
{
    internal const string Name = "Observability";
}
