using System.Net;
using CLOOPS.microservices;
using Xunit;

namespace cloops.microservices.sdk.Tests;

public class ManticoreTransportTests
{
    private sealed record Doc(long Id, string Title);

    [Fact]
    public async Task AnErrorInsideHttp200IsAFailure()
    {
        var sql = Reply(HttpStatusCode.OK, """[{"total":0,"error":"P01: syntax error","warning":""}]""");
        var select = Reply(HttpStatusCode.OK, """{"error":"unknown table"}""");

        var first = await Assert.ThrowsAsync<ManticoreException>(() => sql.ExecuteAsync($"DROP TABLE x"));
        var second = await Assert.ThrowsAsync<ManticoreException>(() => select.QueryAsync<Doc>($"SELECT * FROM x"));

        Assert.Equal(("P01: syntax error", true), (first.Message, first.Rejected));
        Assert.Equal(("unknown table", true), (second.Message, second.Rejected));
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, """{"error":{"type":"x","reason":"unknown column"},"status":409}""", "unknown column", true)]
    [InlineData(HttpStatusCode.InternalServerError, """{"error":"no such table"}""", "no such table", true)]
    [InlineData(HttpStatusCode.ServiceUnavailable, """{"error":"overloaded"}""", "overloaded", false)]
    [InlineData(HttpStatusCode.BadGateway, "<html>", "Manticore returned HTTP 502.", false)]
    public async Task AnErrorStatusKeepsManticoresReason(HttpStatusCode status, string body, string message, bool rejected)
    {
        var ex = await Assert.ThrowsAsync<ManticoreException>(() => Reply(status, body).ExecuteAsync($"SELECT 1"));

        Assert.Equal((message, rejected), (ex.Message, ex.Rejected));
    }

    [Fact]
    public async Task ATimeoutIsNotReportedAsCancellation()
    {
        var hang = new Handler(async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return null!; });
        var manticore = new Manticore(new SingleClientFactory(hang) { Timeout = TimeSpan.FromMilliseconds(50) });

        Assert.False((await Assert.ThrowsAsync<ManticoreException>(() => manticore.ExecuteAsync($"SELECT 1"))).Rejected);

        using var cancelled = new CancellationTokenSource(10);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new Manticore(new SingleClientFactory(hang)).ExecuteAsync($"SELECT 1", cancelled.Token));
    }

    internal static Manticore Reply(HttpStatusCode status, string body)
        => new(new SingleClientFactory(new Handler((_, _) => Task.FromResult(Json(status, body)))));

    internal static HttpResponseMessage Json(HttpStatusCode status, string body)
        => new(status) { Content = new StringContent(body) };

    internal sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => send(request, ct);
    }
}
