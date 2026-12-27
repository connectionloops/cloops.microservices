using System.Net;
using CLOOPS.microservices;
using Xunit;
using static cloops.microservices.sdk.Tests.ManticoreTransportTests;

namespace cloops.microservices.sdk.Tests;

public class ManticoreBulkTests
{
    private sealed record Doc(long Id, string Title);

    [Fact]
    public async Task ABulkReplaceIsChunkedAndIsolatesTheBadDocument()
    {
        var sizes = new List<int>();
        var manticore = new Manticore(new SingleClientFactory(new Handler(async (request, ct) =>
        {
            var lines = (await request.Content!.ReadAsStringAsync(ct)).Split('\n', StringSplitOptions.RemoveEmptyEntries);
            sizes.Add(lines.Length);
            return lines.Any(l => l.Contains("\"bad\""))
                ? Json(HttpStatusCode.InternalServerError, """{"items":[],"errors":true,"error":"nope"}""")
                : Json(HttpStatusCode.OK, """{"items":[],"errors":false,"error":""}""");
        })));
        var documents = Enumerable.Range(1, 2500).Select(i => new Doc(i, i == 1700 ? "bad" : "good")).ToList();

        var ex = await Assert.ThrowsAsync<ManticoreBulkException>(() => manticore.ReplaceManyAsync("t", documents));

        Assert.Equal((documents[1699], "nope"), (Assert.Single(ex.Failures).Document, ex.Failures[0].Error));
        Assert.Equal([1000, 1000, 500], sizes.Where(s => s >= 500).Take(3));
        Assert.Equal(500, sizes[^1]);
        Assert.InRange(sizes.Count, 3, 25);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 1)]
    [InlineData(1, 100_000)]
    public async Task ABulkReplaceStopsAfterOneHundredRejections(int badEvery, int titleLength)
    {
        var requests = 0;
        var manticore = new Manticore(new SingleClientFactory(new Handler(async (request, ct) =>
        {
            requests++;
            return (await request.Content!.ReadAsStringAsync(ct)).Contains("\"bad")
                ? Json(HttpStatusCode.InternalServerError, """{"errors":true,"error":"nope"}""")
                : Json(HttpStatusCode.OK, """{"errors":false,"error":""}""");
        })));
        var padding = new string('x', titleLength);

        var ex = await Assert.ThrowsAsync<ManticoreBulkException>(() => manticore.ReplaceManyAsync(
            "t", Enumerable.Range(1, 5000).Select(i => new Doc(i, (i % badEvery == 0 ? "bad" : "good") + padding))));

        Assert.Equal(100, ex.Failures.Count);
        Assert.True(ex.StoppedEarly);
        Assert.InRange(requests, 100, 500);
    }

    [Fact]
    public async Task ABulkReplaceDoesNotFanOutWhenEveryConnectionIsReset()
    {
        var requests = 0;
        var manticore = new Manticore(new SingleClientFactory(new Handler((_, _) =>
        {
            requests++;
            throw new HttpRequestException("reset", new IOException("Broken pipe"));
        })));

        var ex = await Assert.ThrowsAsync<ManticoreException>(
            () => manticore.ReplaceManyAsync("t", Enumerable.Range(1, 5000).Select(i => new Doc(i, "x"))));

        Assert.False(ex.Rejected);
        Assert.InRange(requests, 2, 12);
    }

    [Fact]
    public async Task ABulkReplaceStopsWhenManticoreGoesAway()
    {
        var calls = 0;
        var manticore = new Manticore(new SingleClientFactory(new Handler((_, _) =>
        {
            calls++;
            throw new HttpRequestException("refused");
        })));

        var ex = await Assert.ThrowsAsync<ManticoreException>(() => manticore.ReplaceManyAsync("t", [new Doc(1, "a"), new Doc(2, "b")]));

        Assert.Equal((false, 1), (ex.Rejected, calls));
    }
}
