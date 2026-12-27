using System.Diagnostics;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Exporter;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Serilog;

namespace CLOOPS.microservices;

public partial class App
{
    // The app's own spans, and NATS.Net's publish/request/receive spans.
    private string[] TraceSources => [appSettings.AssemblyName, "NATS.Net"];

    private bool ExportsTelemetry => !string.IsNullOrEmpty(appSettings.OtelEndpoint);

    private void ConfigureOTEL()
    {
        if (!ExportsTelemetry)
        {
            Log.Information("ℹ️ OTELENDPOINT is not set: telemetry export is off, logs still carry trace IDs");
            return;
        }

        builder.Services.AddOpenTelemetry()
            .ConfigureResource(DescribeService)
            .WithMetrics(metrics => metrics
                .AddMeter("AppMetrics", "NatsMetrics")
                .AddMeter("Microsoft.AspNetCore.Hosting") // http.server.request.duration, tagged by route template
                .AddHttpClientInstrumentation()
                .AddSqlClientInstrumentation()
                .AddRuntimeInstrumentation()
                .AddOtlpExporter(ConfigureExporter))
            .WithTracing(tracing => tracing
                .AddSource(TraceSources)
                .AddAspNetCoreInstrumentation(o => o.Filter = context => !IsProbe(context.Request.Path))
                .AddHttpClientInstrumentation()
                .AddSqlClientInstrumentation()
                .AddOtlpExporter(ConfigureExporter));
        Log.Information("✅ Configured OpenTelemetry");
    }

    /// <summary>
    /// Keeps trace IDs in logs and headers for whatever OpenTelemetry does not record.
    /// Listeners are process-wide, so this one must live exactly as long as the app runs.
    /// </summary>
    private ActivityListener KeepTraceIds() => ExportsTelemetry
        ? TraceIdPropagation.EnableUnsampled(TraceSources)
        : TraceIdPropagation.Enable([.. TraceSources, "Microsoft.AspNetCore"]);

    /// <summary>Runs after everything stopped. Side by side, so an unresponsive collector delays exit by one timeout, not two.</summary>
    private void StopTelemetry(IServiceProvider services)
    {
        const int timeoutMs = 5000;
        Parallel.Invoke(
            () => services.GetService<TracerProvider>()?.Shutdown(timeoutMs),
            () => services.GetService<MeterProvider>()?.Shutdown(timeoutMs));
    }

    private void DescribeService(ResourceBuilder resource) => resource
        .AddService(
            serviceName: appSettings.AssemblyName,
            serviceVersion: Assembly.GetEntryAssembly()?.GetName().Version?.ToString(),
            serviceInstanceId: Environment.MachineName)
        .AddAttributes(new Dictionary<string, object>
        {
            ["cluster"] = appSettings.Cluster,
            ["app"] = appSettings.AssemblyName,
            ["job"] = appSettings.AssemblyName
        });

    private void ConfigureExporter(OtlpExporterOptions options)
    {
        options.Endpoint = new Uri(appSettings.OtelEndpoint);
        options.Headers = appSettings.OtelHeaders;
        options.Protocol = OtlpExportProtocol.Grpc;
    }

    private static bool IsProbe(string? path) => path is "/healthz" or "/readyz";
}
