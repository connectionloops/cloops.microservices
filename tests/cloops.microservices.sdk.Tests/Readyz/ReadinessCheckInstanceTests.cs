using CLOOPS.microservices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace cloops.microservices.sdk.Tests;

/// <summary>A class may be a readiness check and a worker, service or cache at once; the probe must see the instance that works.</summary>
public class ReadinessCheckInstanceTests
{
    [Fact]
    public void Worker_IsTheProbedInstance() => AssertSingleInstance<IHostedService>(s => s.AddSingleton<IHostedService, Dual>());

    [Fact]
    public void ServiceWithInterface_IsTheProbedInstance() => AssertSingleInstance<IDual>(s => s.AddSingleton<IDual, Dual>());

    [Fact]
    public void ServiceWithoutInterface_IsTheProbedInstance() => AssertSingleInstance<Dual>(s => s.AddSingleton<Dual>());

    [Fact]
    public void AliasedCache_IsTheProbedInstance() => AssertSingleInstance<IDual>(s =>
        s.AddSingleton<Dual>().AddSingleton<IDual>(sp => sp.GetRequiredService<Dual>()));

    [Fact]
    public void CheckTheAppRegisteredItself_IsProbedOnce() =>
        AssertSingleInstance<IReadinessCheck>(s => s.AddSingleton<IReadinessCheck, Dual>());

    [Fact]
    public void WorkerObject_IsTheProbedInstance() => AssertSingleInstance<IHostedService>(s => s.AddSingleton<IHostedService>(new Dual()));

    [Fact]
    public void CheckObjectTheContainerCannotBuild_IsProbedOnce() => AssertProbedOnce(s => s.AddSingleton<IReadinessCheck>(new Limit(3)));

    [Fact]
    public void CheckFactory_IsProbedOnce() => AssertProbedOnce(s => s.AddSingleton<IReadinessCheck>(_ => new Limit(3)));

    [Fact]
    public void TwoCheckObjectsOfOneClass_AreBothProbed()
    {
        var checks = ProbedChecks(
            s => s.AddSingleton<IReadinessCheck>(new Limit(3)).AddSingleton<IReadinessCheck>(new Limit(4)), typeof(Limit), out _);

        Assert.Equal(["limit 3", "limit 4"], checks.Select(c => c.Name));
    }

    private static void AssertProbedOnce(Action<IServiceCollection> register) =>
        Assert.Equal("limit 3", Assert.Single(ProbedChecks(register, typeof(Limit), out _)).Name);

    private static void AssertSingleInstance<TService>(Action<IServiceCollection> register) where TService : class
    {
        var checks = ProbedChecks(register, typeof(Dual), out var provider);

        Assert.Same(Assert.Single(provider.GetServices<TService>()), Assert.Single(checks));
    }

    private static IReadinessCheck[] ProbedChecks(Action<IServiceCollection> register, Type appType, out IServiceProvider provider)
    {
        var services = new ServiceCollection();
        services.AddKeyedSingleton<string>("other", "keyed registrations are left alone");
        register(services);
        App.AddReadinessChecks(services, [appType]);
        provider = services.BuildServiceProvider();
        return [.. App.ResolveReadinessChecks(provider, [appType])];
    }

    private interface IDual;

    private sealed class Dual : BackgroundService, IDual, IReadinessCheck
    {
        public string Name => "dual";

        public Task<bool> IsReadyAsync(CancellationToken ct) => Task.FromResult(true);

        protected override Task ExecuteAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class Limit(int max) : IReadinessCheck
    {
        public string Name => $"limit {max}";

        public Task<bool> IsReadyAsync(CancellationToken ct) => Task.FromResult(true);
    }
}
