using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SampleService.Controllers;
using SampleService.Models;
using SampleService.Orders.services;
using SampleService.Services;
using SampleService.Services.Background;
using SampleService.Services.Http;
using Xunit;

namespace cloops.microservices.sdk.Tests.Startup;

[Collection(AppCollection.Name)]
public class ConventionRegistrationTests
{
    private readonly IServiceCollection services = new TestApp(TestApp.SampleService).App.builder.Services;

    [Theory]
    [InlineData(typeof(IOrderHandler), typeof(OrderController))]
    [InlineData(typeof(PlainController), typeof(PlainController))]
    [InlineData(typeof(IGreeter), typeof(Greeter))]
    [InlineData(typeof(PlainService), typeof(PlainService))]
    [InlineData(typeof(LowerCaseNamespaceService), typeof(LowerCaseNamespaceService))]
    [InlineData(typeof(IWeatherApi), typeof(WeatherApi))]
    [InlineData(typeof(PlainApi), typeof(PlainApi))]
    [InlineData(typeof(IPlacedApi), typeof(PlacedApi))]
    [InlineData(typeof(IOrderRepository), typeof(OrderRepository))]
    public void RegistersOnce_AsASingletonBehindItsInterface(Type service, Type implementation)
    {
        var descriptor = Assert.Single(services, s => s.ImplementationType == implementation);
        Assert.Equal(service, descriptor.ServiceType);
        Assert.Equal(ServiceLifetime.Singleton, descriptor.Lifetime);
    }

    [Theory]
    [InlineData(typeof(NotAService))]
    [InlineData(typeof(AbstractService))]
    [InlineData(typeof(PlainService.Nested))]
    [InlineData(typeof(NotAHostedService))]
    [InlineData(typeof(ForgottenApi))]
    [InlineData(typeof(IDisposable))]
    [InlineData(typeof(SampleService.Forest.NotRest))]
    [InlineData(typeof(SampleService.WebServices.NotInAServicesNamespace))]
    public void LeavesOutWhatTheConventionsDoNotCover(Type type) =>
        Assert.DoesNotContain(services, s => s.ServiceType == type || s.ImplementationType == type);

    [Fact]
    public async Task StartedApp_InjectsDependenciesAndRunsBackgroundServices()
    {
        await using var app = new TestApp(TestApp.SampleService, ("REST_API_SECRET", "s3cret"));
        await app.StartAsync();

        Assert.Same(app.Services.GetRequiredService<IGreeter>(), app.Services.GetRequiredService<PlainController>().Greeter);
        Assert.Same(app.Services.GetRequiredService<IOrderRepository>(), app.Services.GetRequiredService<IRepository>());
        var heartbeat = Assert.Single(app.Services.GetServices<IHostedService>().OfType<Heartbeat>());
        await heartbeat.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(heartbeat.Ran);
    }
}
