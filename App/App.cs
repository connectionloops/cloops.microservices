using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;

namespace CLOOPS.microservices;

/// <summary>
/// Coordinates dependency injection setup and application startup.
/// </summary>
public partial class App
{
    /// <summary>
    /// The application settings
    /// </summary>
    public BaseAppSettings appSettings;
    /// <summary>
    /// The host application builder
    /// </summary>
    public WebApplicationBuilder builder;

    /// <summary>
    /// The host application
    /// </summary>
    public WebApplication? host;

    /// <summary>
    /// Creates the DI pipeline and starts the application.
    /// </summary>
    /// <param name="introMessageProvider">Optional function that takes BaseAppSettings and WebApplicationBuilder and returns a custom intro message. If not provided, a default message will be used.</param>
    public App(Func<BaseAppSettings, WebApplicationBuilder, string>? introMessageProvider = null)
    {
        appSettings = new BaseAppSettings();
        ConfigureThreadPool();
        builder = WebApplication.CreateSlimBuilder();
        ConfigureRestListener();
        PrintBanner(introMessageProvider);
        ConfigureLogger();

        builder.Services.AddSingleton(appSettings);
        Log.Information("✅ Mapped AppSettings");

        ConfigureDb();
        RegisterBackgroundQueue(); // first, because hosted services stop in reverse: it drains after its producers stopped
        ConfigureNats();
        ConfigureOTEL();
        ConfigureCaching();
        ConfigureObjectStorage();
        ConfigureManticore();
        ConfigureFeatureFlags();
        ConfigureNatsTokenMinting();

        RegisterControllers();
        RegisterServices();
        RegisterRestEndpoints();
        RegisterHttpServices();

        // Hosted services start in registration order:
        // background queue → NATS connection → migrations → outbox and inbox → cache (incl. optional blocking hydration) → background jobs.
        // They stop in reverse, and RunAsync adds the NATS consumers last, so consumers drain while everything they use is still up.
        RegisterMigrations();
        RegisterOutbox();
        RegisterInbox();
        ConfigureTigerBeetle(appSettings);
        ConfigureSnowflake();
        ConfigureReadiness();
        RegisterCacheServices();
        RegisterBackgroundServices();
    }

    /// <summary>
    /// Runs the application asynchronously
    /// usage: await app.RunAsync().ConfigureAwait(false);
    /// </summary>
    /// <returns>A task that represents the asynchronous operation</returns>
    public Task RunAsync()
    {
        // These need to see what the app itself registered after the constructor.
        AddReadinessChecks(builder.Services, GetTargetTypes());
        RegisterNatsConsumers();
        LogUnregisteredHttpServices();

        // build it
        host = builder.Build();
        MapRestEndpoints(host);
        return RunHostAsync(host);
    }

    // What host.RunAsync() does, plus one step between stopping and disposing, and a normal exit for a stop during startup.
    private async Task RunHostAsync(WebApplication host)
    {
        using var traceIds = KeepTraceIds();
        try
        {
            await host.StartAsync().ConfigureAwait(false);
            await host.WaitForShutdownAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (StoppedDuringStartup(host))
        {
            Log.Information("ℹ️ Stopped during startup");
        }
        finally
        {
            StopTelemetry(host.Services);
            await host.DisposeAsync().ConfigureAwait(false);
        }
    }

    // A crashed background service also stops the host, and that must not look like a normal exit.
    private static bool StoppedDuringStartup(WebApplication host) =>
        host.Lifetime.ApplicationStopping.IsCancellationRequested
        && !host.Lifetime.ApplicationStarted.IsCancellationRequested
        && !host.Services.GetServices<IHostedService>().OfType<BackgroundService>().Any(s => s.ExecuteTask is { IsFaulted: true });

    private void ConfigureThreadPool()
    {
        // Give the ThreadPool headroom under bursty loads
        ThreadPool.GetMinThreads(out var worker, out var io);
        var cpu = Environment.ProcessorCount;
        // bump min worker threads: enough to keep responders busy, not too high
        ThreadPool.SetMinThreads(Math.Max(worker, cpu * 2), io);
    }
}
