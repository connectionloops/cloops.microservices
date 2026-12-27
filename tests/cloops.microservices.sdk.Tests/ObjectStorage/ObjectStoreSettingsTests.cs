using CLOOPS.microservices;
using Xunit;

namespace cloops.microservices.sdk.Tests;

[Collection(AppCollection.Name)]
public class ObjectStoreSettingsTests
{
    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("1", true)]
    [InlineData("True", true)]
    [InlineData("0", false)]
    [InlineData(" false ", false)]
    public void Use_ssl_is_parsed_tolerantly(string? value, bool expected)
    {
        Environment.SetEnvironmentVariable("MINIO_USE_SSL", value);
        try { Assert.Equal(expected, new BaseAppSettings().ObjectStoreUseSsl); }
        finally { Environment.SetEnvironmentVariable("MINIO_USE_SSL", null); }
    }

    [Theory]
    [InlineData(null, "us-east-1")]
    [InlineData("eu-west-9", "eu-west-9")]
    public async Task Requests_are_signed_for_the_configured_region(string? value, string expected)
    {
        Environment.SetEnvironmentVariable("MINIO_REGION", value);
        BaseAppSettings settings;
        try
        {
            settings = new BaseAppSettings { ObjectStoreEndpoint = "minio:9000", ObjectStoreAccessKey = "a", ObjectStoreSecretKey = "s" };
        }
        finally { Environment.SetEnvironmentVariable("MINIO_REGION", null); }

        var url = await ((IObjectStore)new S3ObjectStore(settings)).PresignGetAsync("b", "k", TimeSpan.FromMinutes(1));

        Assert.Contains($"%2F{expected}%2Fs3%2F", url.Query);
    }
}
