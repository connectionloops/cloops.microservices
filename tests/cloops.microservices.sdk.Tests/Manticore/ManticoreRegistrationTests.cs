using CLOOPS.microservices;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace cloops.microservices.sdk.Tests;

[Collection(AppCollection.Name)]
public class ManticoreRegistrationTests
{
    [Fact]
    public void IsRegisteredOnlyWhenTheUrlIsSet()
    {
        Environment.SetEnvironmentVariable("MANTICORE_URL", null);
        Assert.DoesNotContain(new App(NoIntro).builder.Services, s => s.ServiceType == typeof(IManticore));

        Environment.SetEnvironmentVariable("MANTICORE_URL", "http://localhost:9308/");
        try
        {
            using var services = new App(NoIntro).builder.Services.BuildServiceProvider();

            Assert.IsType<Manticore>(services.GetRequiredService<IManticore>());
            Assert.Equal(new Uri("http://localhost:9308/"), services.GetRequiredService<IHttpClientFactory>().CreateClient(Manticore.ClientName).BaseAddress);
        }
        finally
        {
            Environment.SetEnvironmentVariable("MANTICORE_URL", null);
        }
    }

    private static string NoIntro(BaseAppSettings settings, Microsoft.AspNetCore.Builder.WebApplicationBuilder builder) => "";
}
