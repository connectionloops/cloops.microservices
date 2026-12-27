using CLOOPS.microservices;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace cloops.microservices.sdk.Tests;

[Collection(AppCollection.Name)]
public class ObjectStoreRegistrationTests
{
    [Fact]
    public void The_store_is_registered_only_when_the_endpoint_is_set()
    {
        Assert.DoesNotContain(new App().builder.Services, d => d.ServiceType == typeof(IObjectStore));

        WithEnvironment("key", "secret", () =>
            Assert.Single(new App().builder.Services, d => d.ServiceType == typeof(IObjectStore)));
    }

    [Theory]
    [InlineData(null, "the-secret", "MINIO_ACCESS_KEY")]
    [InlineData("the-key", null, "MINIO_SECRET_KEY")]
    [InlineData(null, null, "MINIO_ACCESS_KEY, MINIO_SECRET_KEY")]
    public void A_missing_key_logs_one_warning_and_leaves_storage_off(string? accessKey, string? secretKey, string missing) =>
        WithEnvironment(accessKey, secretKey, () =>
        {
            var console = Console.Out;
            using var log = new StringWriter();
            Console.SetOut(log);
            try
            {
                Assert.DoesNotContain(new App().builder.Services, d => d.ServiceType == typeof(IObjectStore));
            }
            finally { Console.SetOut(console); }

            var warning = Assert.Single(log.ToString().Split('\n'), line => line.Contains("Object storage is off"));
            Assert.Contains($"\"Missing\":\"{missing}\"", warning);
            Assert.DoesNotContain("the-", warning);
        });

    private static void WithEnvironment(string? accessKey, string? secretKey, Action action)
    {
        Set("minio.internal:9000", accessKey, secretKey);
        try { action(); }
        finally { Set(null, null, null); }
    }

    private static void Set(string? endpoint, string? accessKey, string? secretKey)
    {
        Environment.SetEnvironmentVariable("MINIO_ENDPOINT", endpoint);
        Environment.SetEnvironmentVariable("MINIO_ACCESS_KEY", accessKey);
        Environment.SetEnvironmentVariable("MINIO_SECRET_KEY", secretKey);
    }
}
