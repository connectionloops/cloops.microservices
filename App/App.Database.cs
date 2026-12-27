using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Serilog;

namespace CLOOPS.microservices;

public partial class App
{
    private void ConfigureDb()
    {
        if (!string.IsNullOrEmpty(appSettings.ConnectionString))
        {
            builder.Services.AddSingleton<IDB>(new DB(appSettings.ConnectionString));
            // SqlClient has its own instrumentation package; Npgsql emits these natively and is silent when unused.
            builder.Services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddSource("Npgsql"));
            builder.Services.ConfigureOpenTelemetryMeterProvider(metrics => metrics.AddMeter("Npgsql"));
            Log.Information("✅ Configured DB");
        }
    }

    private void RegisterMigrations()
    {
        builder.Services.AddSingleton<MigrationGate>();
        builder.Services.AddHostedService<DbMigrationHostedService>();
        Log.Information("✅ Registered DB migration hosted service");
    }
}
