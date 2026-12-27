using System.Diagnostics;
using CLOOPS.microservices;
using Xunit;

namespace cloops.microservices.sdk.Tests.Observability;

[Collection(ObservabilityCollection.Name)]
public class TraceIdPropagationTests
{
    [Fact]
    public void Creates_activities_only_for_the_named_sources()
    {
        using var listener = TraceIdPropagation.Enable("listened");
        using var listened = new ActivitySource("listened");
        using var other = new ActivitySource("other");

        using var activity = listened.StartActivity("work");

        Assert.NotNull(activity);
        Assert.Null(other.StartActivity("work"));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(ActivityTraceFlags.Recorded, true)]
    [InlineData(ActivityTraceFlags.None, false)]
    public void Samples_new_traces_and_otherwise_keeps_the_callers_decision(ActivityTraceFlags? caller, bool sampled)
    {
        using var listener = TraceIdPropagation.Enable("listened");
        using var source = new ActivitySource("listened");
        var parent = caller is { } flags
            ? new ActivityContext(ActivityTraceId.CreateRandom(), ActivitySpanId.CreateRandom(), flags, isRemote: true)
            : default;

        using var activity = source.StartActivity("work", ActivityKind.Consumer, parent);

        Assert.Equal(sampled, activity!.Recorded);
    }
}
