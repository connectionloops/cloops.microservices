using System.Collections.Concurrent;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace cloops.microservices.sdk.Tests;

/// <summary>Collects what goes to Serilog's process-wide logger, at warning level or above, until disposed. Needs <see cref="AppCollection"/>.</summary>
internal sealed class SerilogCapture : ILogEventSink, IDisposable
{
    private readonly ILogger original = Log.Logger;
    private readonly ConcurrentQueue<LogEvent> events = new();

    internal SerilogCapture() => Log.Logger = new LoggerConfiguration().MinimumLevel.Warning().WriteTo.Sink(this).CreateLogger();

    internal IEnumerable<string> Messages => events.Select(e => $"{e.Level}: {e.RenderMessage()}");

    public void Emit(LogEvent logEvent) => events.Enqueue(logEvent);

    public void Dispose() => Log.Logger = original;
}
