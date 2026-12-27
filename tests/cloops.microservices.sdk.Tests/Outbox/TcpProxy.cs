using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace cloops.microservices.sdk.Tests.Outbox;

/// <summary>Sits between a client and the server so a test can cut and restore the connection.</summary>
internal sealed class TcpProxy : IDisposable
{
    private readonly Uri target;
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly ConcurrentBag<TcpClient> open = [];
    private volatile bool cut;

    public TcpProxy(string target)
    {
        this.target = new Uri(target);
        listener.Start();
        _ = AcceptAsync();
    }

    public string Url => $"nats://{listener.LocalEndpoint}";

    public void Cut()
    {
        cut = true;
        foreach (var client in open)
            client.Close();
    }

    public void Restore() => cut = false;

    public void Dispose()
    {
        Cut();
        listener.Stop();
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                var inbound = await listener.AcceptTcpClientAsync();
                if (cut)
                {
                    inbound.Close();
                    continue;
                }

                var outbound = new TcpClient();
                await outbound.ConnectAsync(target.Host, target.Port);
                open.Add(inbound);
                open.Add(outbound);
                _ = PipeAsync(inbound, outbound);
                _ = PipeAsync(outbound, inbound);
            }
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
            // Disposed.
        }
    }

    private static async Task PipeAsync(TcpClient from, TcpClient to)
    {
        try
        {
            await from.GetStream().CopyToAsync(to.GetStream());
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // Cut.
        }

        from.Close();
        to.Close();
    }
}
