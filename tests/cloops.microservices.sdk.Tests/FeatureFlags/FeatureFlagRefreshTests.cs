using System.Diagnostics;
using CLOOPS.microservices;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace cloops.microservices.sdk.Tests;

/// <summary>
/// Covers background refresh, GrowthBook outages, and running without GrowthBook.
/// </summary>
[Collection(AppCollection.Name)]
public class FeatureFlagRefreshTests
{
    private const string On = """{ "checkout": { "defaultValue": true } }""";
    private const string Off = """{ "checkout": { "defaultValue": false } }""";

    [Fact]
    public async Task ChangedDefinitions_AreSeenWithoutARestart()
    {
        await using var growthBook = await FakeGrowthBook.StartAsync(Off);
        await using var host = await FlagsHost.StartAsync(growthBook.Url);
        await FlagsHost.WaitUntilAsync(() => growthBook.Requests > 1);
        Assert.False(host.Flags.IsOn("checkout"));

        growthBook.Features = On;

        await FlagsHost.WaitUntilAsync(() => host.Flags.IsOn("checkout"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("""{ "checkout": null }""")]
    public async Task BadAnswerAfterStartup_KeepsTheLastKnownFlags(string? badAnswer)
    {
        await using var growthBook = await FakeGrowthBook.StartAsync(On);
        await using var host = await FlagsHost.StartAsync(growthBook.Url);
        await FlagsHost.WaitUntilAsync(() => host.Flags.IsOn("checkout"));

        growthBook.Features = badAnswer;
        var before = growthBook.Requests;
        await FlagsHost.WaitUntilAsync(() => growthBook.Requests > before + 3);

        Assert.True(host.Flags.IsOn("checkout"));
    }

    [Fact]
    public async Task EmptyPayload_LogsOneWarning()
    {
        await using var growthBook = await FakeGrowthBook.StartAsync("{}");
        await using var host = await FlagsHost.StartAsync(growthBook.Url);
        await FlagsHost.WaitUntilAsync(() => growthBook.Requests > 3);

        Assert.Contains("no features", Assert.Single(host.Warnings));
    }

    [Fact]
    public async Task NullFlag_ReadsAsUnknown_AndLeavesTheOthersWorking()
    {
        await using var growthBook = await FakeGrowthBook.StartAsync("""{ "checkout": { "defaultValue": true }, "broken": null }""");
        await using var host = await FlagsHost.StartAsync(growthBook.Url);
        await FlagsHost.WaitUntilAsync(() => host.Flags.IsOn("checkout"));

        Assert.False(host.Flags.IsOn("broken"));
        Assert.Equal(50, host.Flags.Get("broken", 50));
    }

    [Fact]
    public async Task OutageAtStartup_ServesDefaults_ThenRecovers()
    {
        await using var growthBook = await FakeGrowthBook.StartAsync(features: null);
        await using var host = await FlagsHost.StartAsync(growthBook.Url);
        await FlagsHost.WaitUntilAsync(() => growthBook.Requests > 2);
        Assert.False(host.Flags.IsOn("checkout"));
        Assert.True(host.Flags.Get("checkout", true));

        growthBook.Features = On;

        await FlagsHost.WaitUntilAsync(() => host.Flags.IsOn("checkout"));
    }

    [Fact]
    public async Task HungGrowthBook_DelaysNeitherStartupNorEvaluationNorShutdown()
    {
        await using var growthBook = await FakeGrowthBook.StartAsync(On);
        growthBook.Hang = true;
        var elapsed = Stopwatch.StartNew();

        await using (var host = await FlagsHost.StartAsync(growthBook.Url))
        {
            await FlagsHost.WaitUntilAsync(() => growthBook.Requests == 1);
            Assert.Equal(50, host.Flags.Get("page-size", 50));
        }

        Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(5), $"Took {elapsed.Elapsed}.");
    }

    [Fact]
    public void WithoutAClientKey_TheAppStillInjectsFlags_ThatReturnDefaults()
    {
        var app = new App(introMessageProvider: (_, _) => "");
        using var provider = app.builder.Services.BuildServiceProvider();

        var flags = provider.GetRequiredService<IFeatureFlags>();

        Assert.False(flags.IsOn("checkout", new { id = "u1" }));
        Assert.Equal(50, flags.Get("page-size", 50));
        Assert.DoesNotContain(app.builder.Services, s => s.ServiceType == typeof(GrowthBook.MultiUser.GrowthBookClient));
    }
}
