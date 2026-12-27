using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace CLOOPS.microservices;

public partial class App
{
    private readonly Dictionary<string, QueueSettings> queueSettings = [];

    /// <summary>
    /// Changes the limits of one <see cref="IBackgroundQueue"/> queue. Optional; call it before <see cref="RunAsync"/>.
    /// </summary>
    /// <param name="name">The queue name.</param>
    /// <param name="concurrency">How many jobs run at once. 1 keeps them in order.</param>
    /// <param name="capacity">How many jobs may wait before callers are held back.</param>
    public void ConfigureQueue(string name, int concurrency = QueueSettings.DefaultConcurrency, int capacity = QueueSettings.DefaultCapacity)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentOutOfRangeException.ThrowIfLessThan(concurrency, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        if (host is not null)
        {
            throw new InvalidOperationException("Call ConfigureQueue before RunAsync.");
        }

        queueSettings[name] = new QueueSettings(concurrency, capacity);
    }

    private void RegisterBackgroundQueue()
    {
        builder.Services.AddSingleton<BackgroundQueueTelemetry>();
        builder.Services.AddSingleton(sp => new BackgroundQueue(queueSettings, sp.GetRequiredService<BackgroundQueueTelemetry>()));
        builder.Services.AddSingleton<IBackgroundQueue>(sp => sp.GetRequiredService<BackgroundQueue>());
        builder.Services.AddHostedService(sp => sp.GetRequiredService<BackgroundQueue>());
        Log.Information("✅ Registered background queue");
    }
}
