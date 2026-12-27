using Microsoft.Extensions.Hosting;

namespace SampleService.Services.Background;

public class Heartbeat : BackgroundService
{
    public bool Ran { get; private set; }

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Ran = true;
        return Task.CompletedTask;
    }
}

public class NotAHostedService;
