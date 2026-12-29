using Xunit;

namespace cloops.microservices.sdk.Tests.Configuration;

[Collection(AppCollection.Name)]
public class EnvironmentVariableTests
{
    [Theory]
    [InlineData("", true)]
    [InlineData(" ", true)]
    [InlineData("1", true)]
    [InlineData("True", true)]
    [InlineData("0", false)]
    [InlineData(" FALSE ", false)]
    public void Settings_AcceptBooleansAndFallBackWhenEmpty(string value, bool expected) => With(value, () =>
    {
        Assert.Equal(expected, new BaseAppSettings().EnableRestEndpoints);
        Assert.Equal(expected, new BaseAppSettings().ObjectStoreUseSsl);
    });

    [Fact]
    public void AnythingElse_FailsNamingTheVariable() => With("yes please", () =>
        Assert.Contains("ENABLE_REST_ENDPOINTS", Assert.Throws<InvalidOperationException>(() => new BaseAppSettings()).Message));

    [Theory]
    [InlineData("", 8080, 0UL)]
    [InlineData(" ", 8080, 0UL)]
    [InlineData("0", 0, 0UL)]
    [InlineData(" 9000 ", 9000, 9000UL)]
    public void Numbers_FallBackOnlyWhenEmpty(string value, int port, ulong clusterId)
    {
        using var environment = new TestEnvironment();
        environment.Set("REST_PORT", value);
        environment.Set("TB_CLUSTER_ID", value);

        Assert.Equal(port, new BaseAppSettings().RestPort);
        Assert.Equal(clusterId, new BaseAppSettings().TigerBeetleClusterId);
    }

    [Theory]
    [InlineData("REST_PORT", "http")]
    [InlineData("REST_PORT", "65536")]
    [InlineData("REST_PORT", "-1")]
    [InlineData("TB_CLUSTER_ID", "0x1")]
    [InlineData("TB_CLUSTER_ID", "1.5")]
    [InlineData("HTTP_TIMEOUT_SECONDS", "0")]
    [InlineData("HTTP_TIMEOUT_SECONDS", "-1")]
    [InlineData("HTTP_TIMEOUT_SECONDS", "2.5")]
    [InlineData("NATS_PUBLISH_MAX_RETRIES", "-1")]
    [InlineData("NATS_PUBLISH_MAX_RETRIES", "1.5")]
    [InlineData("NATS_PUBLISH_MAX_RETRIES", "many")]
    [InlineData("NATS_PUBLISH_MAX_RETRIES", "65536")]
    public void InvalidNumbers_FailNamingTheVariable(string name, string value)
    {
        using var environment = new TestEnvironment();
        environment.Set(name, value);

        Assert.StartsWith(name, Assert.Throws<InvalidOperationException>(() => new BaseAppSettings()).Message);
    }

    private static void With(string value, Action test)
    {
        using var environment = new TestEnvironment();
        environment.Set("ENABLE_REST_ENDPOINTS", value);
        environment.Set("MINIO_USE_SSL", value);
        test();
    }
}
