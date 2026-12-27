using CLOOPS.microservices;
using Xunit;

namespace cloops.microservices.sdk.Tests;

/// <summary>
/// Covers what an app gets back for a flag once definitions are loaded.
/// </summary>
public class FeatureFlagEvaluationTests
{
    private const string Definitions = """
        {
          "ready": { "defaultValue": true },
          "off": { "defaultValue": false },
          "page-size": { "defaultValue": 25 },
          "text-number": { "defaultValue": "25" },
          "fraction": { "defaultValue": 25.7 },
          "theme": { "defaultValue": "dark" },
          "for-tenant-42": {
            "defaultValue": false,
            "rules": [{ "condition": { "tenantId": "tenant-42" }, "force": true }]
          },
          "for-u1": {
            "defaultValue": false,
            "rules": [{ "condition": { "id": "7" }, "force": true }]
          },
          "half": {
            "defaultValue": false,
            "rules": [{ "force": true, "coverage": 0.5, "hashAttribute": "id" }]
          }
        }
        """;

    [Fact]
    public async Task IsOn_ReturnsOnOffAndFalseForUnknown() => await WithFlags(flags =>
    {
        Assert.True(flags.IsOn("ready"));
        Assert.False(flags.IsOn("off"));
        Assert.False(flags.IsOn("no-such-flag"));
    });

    [Fact]
    public async Task Get_ConvertsOtherTypesWhenItCan() => await WithFlags(flags =>
    {
        Assert.Equal(25, flags.Get("text-number", 50));
        Assert.Equal(26, flags.Get("fraction", 50));
        Assert.Equal(1, flags.Get("ready", 50));
    });

    [Fact]
    public async Task Get_ReturnsTheValue_OrTheDefaultWhenUnknownOrNotConvertible() => await WithFlags(flags =>
    {
        Assert.Equal(25, flags.Get("page-size", 50));
        Assert.False(flags.Get("off", true));
        Assert.Equal(50, flags.Get("no-such-flag", 50));
        Assert.Equal(50, flags.Get("theme", 50));
    });

    [Fact]
    public async Task Attributes_TargetTheCaller_WhateverTheirShape() => await WithFlags(flags =>
    {
        Assert.True(flags.IsOn("for-tenant-42", new { tenantId = "tenant-42" }));
        Assert.True(flags.IsOn("for-tenant-42", new Tenant("tenant-42")));
        Assert.True(flags.IsOn("for-tenant-42", new Dictionary<string, object> { ["tenantId"] = "tenant-42" }));
        Assert.False(flags.IsOn("for-tenant-42", new { tenantId = "tenant-43" }));
        Assert.False(flags.IsOn("for-tenant-42"));
        Assert.True(flags.IsOn("for-u1", "7"));
        Assert.True(flags.IsOn("for-u1", 7));
    });

    [Fact]
    public async Task ConcurrentCallers_NeverSeeEachOthersAttributes() => await WithFlags(flags =>
        Parallel.For(0, 20_000, i =>
            Assert.Equal(i % 2 == 0, flags.IsOn("for-tenant-42", new { tenantId = i % 2 == 0 ? "tenant-42" : "other" }))));

    [Fact]
    public async Task Rollout_IsStablePerIdAndSplitsUsers() => await WithFlags(flags =>
    {
        var on = Enumerable.Range(0, 1000).Where(i => flags.IsOn("half", $"user-{i}")).ToArray();

        Assert.InRange(on.Length, 400, 600);
        Assert.All(on, i => Assert.True(flags.IsOn("half", $"user-{i}")));
    });

    private static async Task WithFlags(Action<IFeatureFlags> assert)
    {
        await using var growthBook = await FakeGrowthBook.StartAsync(Definitions);
        await using var host = await FlagsHost.StartAsync(growthBook.Url);
        await FlagsHost.WaitUntilAsync(() => host.Flags.IsOn("ready"));
        assert(host.Flags);
    }

    private sealed record Tenant(string TenantId);
}
