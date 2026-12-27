using Xunit;

namespace cloops.microservices.sdk.Tests;

/// <summary>Tests that build an App or change process-wide state (Serilog's logger, environment variables) run one at a time.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class AppCollection
{
    public const string Name = "App";
}
