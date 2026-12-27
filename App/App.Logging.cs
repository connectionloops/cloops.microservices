using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Formatting.Compact;
using Serilog.Sinks.SystemConsole.Themes;

namespace CLOOPS.microservices;

public partial class App
{
    private void ConfigureLogger()
    {
        var environment = builder.Environment.EnvironmentName;
        var loggerConfig = new LoggerConfiguration()
        // Minimum levels
        .MinimumLevel.Information()
        // Override noisy framework namespaces
        .MinimumLevel.Override("System.Net.Http", Serilog.Events.LogEventLevel.Warning)
        .MinimumLevel.Override("Microsoft", Serilog.Events.LogEventLevel.Warning)
        .MinimumLevel.Override("System", Serilog.Events.LogEventLevel.Warning)

        // Enrichers
        .Enrich.FromLogContext()
        .Enrich.WithThreadId()
        .Enrich.WithThreadName()
        .Enrich.WithProperty("Application", appSettings.AssemblyName);
        if (appSettings.Debug)
        {
            loggerConfig = loggerConfig.MinimumLevel.Debug();
        }

        // Configure console sink based on environment
        if (environment.Equals("Production", StringComparison.OrdinalIgnoreCase))
        {
            // Production: Use compact JSON for structured logging
            loggerConfig = loggerConfig.WriteTo.Console(new CompactJsonFormatter());
        }
        else
        {
            // Non-production: Use human-friendly colorful console
            loggerConfig = loggerConfig.Enrich.With<ShortTraceIdEnricher>().WriteTo.Console(
                outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}{Trace:l}] {Message:lj}{NewLine}{Exception}",
                theme: AnsiConsoleTheme.Code
            );
        }

        Log.Logger = loggerConfig.CreateLogger();

        builder.Logging.ClearProviders();
        builder.Logging.AddSerilog(dispose: true);
        Log.Information("✅ Configured Serilog");
    }
}
