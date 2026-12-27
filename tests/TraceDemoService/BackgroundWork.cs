using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace TraceDemoService.Services.Background;

/// <summary>Background work gets a trace ID by starting its own activity.</summary>
public class BackgroundWork(ILogger<BackgroundWork> logger, BaseAppSettings settings) : BackgroundService
{
    private readonly ActivitySource source = new(settings.AssemblyName);

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var activity = source.StartActivity("warm-up");
        logger.LogInformation("background work");
        return Task.CompletedTask;
    }
}
