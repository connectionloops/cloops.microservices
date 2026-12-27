using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;

namespace cloops.microservices.sdk.Tests.Observability;

/// <summary>TraceDemoService running in its own process, with its production JSON logs captured.</summary>
internal sealed class ServiceProcess : IDisposable
{
    private readonly ConcurrentQueue<string> lines = new();
    private readonly Process process;

    internal ServiceProcess(bool consumers, string otelEndpoint, string sampler)
    {
        var start = new ProcessStartInfo("dotnet", Path.Combine(AppContext.BaseDirectory, "TraceDemoService.dll"))
        {
            RedirectStandardOutput = true
        };
        start.Environment["DOTNET_ENVIRONMENT"] = "Production";
        start.Environment["NATS_URL"] = NatsServer.Url;
        start.Environment["ENABLE_NATS_CONSUMERS"] = consumers.ToString();
        start.Environment["REST_PORT"] = "0";
        start.Environment["OTELENDPOINT"] = otelEndpoint;
        start.Environment["OTEL_TRACES_SAMPLER"] = sampler;
        start.Environment["OTEL_TRACES_SAMPLER_ARG"] = "0.1";

        process = Process.Start(start)!;
        process.OutputDataReceived += (_, e) => lines.Enqueue(e.Data ?? "");
        process.BeginOutputReadLine();
    }

    /// <summary>The address TraceDemoService prints once it listens.</summary>
    internal async Task<string> UrlAsync() => (await WaitForLogAsync("Ready at ")).Replace("Ready at ", "");

    /// <summary>Waits for a log line with this message and returns its trace ID, or null if it has none.</summary>
    internal async Task<string?> TraceIdOfAsync(string message)
    {
        var line = await WaitForLogAsync($"\"@mt\":\"{message}");
        return JsonDocument.Parse(line).RootElement.TryGetProperty("@tr", out var id) ? id.GetString() : null;
    }

    internal async Task<string> WaitForLogAsync(string text)
    {
        for (var deadline = DateTime.UtcNow.AddSeconds(90); DateTime.UtcNow < deadline; await Task.Delay(50))
        {
            if (lines.FirstOrDefault(l => l.Contains(text)) is { } line)
            {
                return line;
            }
        }

        throw new TimeoutException($"No log contains '{text}'. Last lines:\n{string.Join('\n', lines.TakeLast(10))}");
    }

    public void Dispose()
    {
        process.Kill(entireProcessTree: true);
        process.WaitForExit();
        process.Dispose();
    }
}
