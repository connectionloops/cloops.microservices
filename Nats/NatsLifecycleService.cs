using CLOOPS.NATS;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CLOOPS.microservices;

/// <summary>
/// Opens the NATS connection, retrying until the server answers, and flushes it at exit.
/// </summary>
public class NatsLifecycleService : BackgroundService, IAsyncDisposable
{
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan FlushTimeout = TimeSpan.FromSeconds(5);

    private readonly ICloopsNatsClient _client;
    private readonly ILogger<NatsLifecycleService> _logger;

    /// <summary>
    /// Creates an instance of NatsLifecycleService Instance
    /// </summary>
    /// <param name="client">Nats Client</param>
    /// <param name="logger">Logger</param>
    /// <param name="sp">Not used; kept for compatibility</param>
    /// <param name="appSettings">Not used; kept for compatibility</param>
    public NatsLifecycleService(
        ICloopsNatsClient client,
        ILogger<NatsLifecycleService> logger,
        IServiceProvider sp,
        BaseAppSettings appSettings
    )
    {
        _client = client;
        _logger = logger;
    }

    /// <summary>
    /// Connects to NATS
    /// </summary>
    /// <param name="stoppingToken">Token to cancel the operation</param>
    /// <returns>A task that represents the asynchronous operation</returns>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _client.Connection.ConnectionDisconnected += (_, e) =>
        {
            _logger.LogError("❌ NATS disconnected.");
            return ValueTask.CompletedTask;
        };

        _client.Connection.ConnectionOpened += (_, e) =>
        {
            _logger.LogInformation("✅ NATS connected");
            return ValueTask.CompletedTask;
        };

        // NATS.Net reconnects by itself, but only after the first connection succeeds.
        // Connects through Connection, because the client's own ConnectAsync has a second retry loop inside, which hides an outage for 2 minutes.
        for (var delay = TimeSpan.FromSeconds(1); ; delay = delay * 2 < MaxRetryDelay ? delay * 2 : MaxRetryDelay)
        {
            try
            {
                await _client.Connection.ConnectAsync().AsTask().WaitAsync(stoppingToken).ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                _logger.LogError("❌ Cannot connect to NATS, retrying in {RetryDelay}: {Error}", delay, ex.Message);
                await Task.Delay(delay, stoppingToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Sends what is still in the client's buffer. Runs on disposal, not on stop, because background jobs may publish until every service has stopped.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        Dispose();
        GC.SuppressFinalize(this);

        if (!BaseUtil.IsNatsConnected(_client))
        {
            return;
        }

        try
        {
            // Disposing the client drops unsent messages; a ping only returns after they are sent.
            using var limit = new CancellationTokenSource(FlushTimeout);
            await _client.PingAsync(limit.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "⚠️ Could not flush NATS before exit; the last published messages may be lost");
        }
    }
}
