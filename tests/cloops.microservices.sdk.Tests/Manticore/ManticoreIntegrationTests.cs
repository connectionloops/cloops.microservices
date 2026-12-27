using System.Text;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using CLOOPS.microservices;
using Xunit;

namespace cloops.microservices.sdk.Tests;

public sealed class ManticoreIntegrationTests : IAsyncLifetime
{
    // The test runs of both target frameworks share one server.
    private static readonly string Table = $"cloops_test_tickets_net{Environment.Version.Major}";

    private static readonly (string, string)[] columns =
    [
        ("title", "text"), ("status", "string"), ("amount", "bigint"), ("rate", "float"),
        ("open", "bool"), ("tags", "json"), ("teams", "multi64"), ("created_at", "timestamp"),
    ];

    private enum Status { Open, [JsonStringEnumMemberName("closed-by-user")] Closed }

    private sealed record Ticket
    {
        public required long Id { get; init; }
        public string Title { get; init; } = "";
        public Status Status { get; init; }
        public long Amount { get; init; }
        public float Rate { get; init; }
        public bool Open { get; init; }
        public string[]? Tags { get; init; }
        public long[]? Teams { get; init; }
        public DateTime CreatedAt { get; init; }
        public string? TitleHighlight { get; init; }
    }

    private sealed record Unmapped(long Id, string Title, string? Nope);

    private sealed record Stats(long Count, long Largest);

    private readonly Manticore manticore = ManticoreServer.UnavailableReason is null ? ManticoreServer.Connect() : null!;

    public async Task InitializeAsync()
    {
        if (manticore is null) return;
        await manticore.ExecuteAsync($"DROP TABLE IF EXISTS {Table:name}");
        await manticore.EnsureTableAsync(Table, columns, "min_infix_len='2'");
    }

    public async Task DisposeAsync()
    {
        if (manticore is not null) await manticore.ExecuteAsync($"DROP TABLE IF EXISTS {Table:name}");
    }

    [ManticoreFact]
    public async Task ADocumentRoundTripsWithEveryType()
    {
        var ticket = new Ticket
        {
            Id = 9007199254740993, Title = "it's \"quoted\" \\ नमस्ते 😀\nline", Status = Status.Closed, Amount = long.MaxValue, Rate = 1.5f,
            Open = true, Tags = ["a'b", "c"], Teams = [1, 1L << 62], CreatedAt = new(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc),
        };
        await manticore.ReplaceAsync(Table, ticket);

        var read = Assert.Single(await manticore.QueryAsync<Ticket>(
            $"SELECT * FROM {Table:name} WHERE id = {ticket.Id} AND status = {Status.Closed} AND tags IN ({"a'b"}) AND created_at = {ticket.CreatedAt}"));

        Assert.Equal(ticket.Tags, read.Tags);
        Assert.Equal(ticket.Teams, read.Teams);
        Assert.Equal(DateTimeKind.Utc, read.CreatedAt.Kind);
        Assert.Equal(ticket, read with { Tags = ticket.Tags, Teams = ticket.Teams });
        var json = Assert.Single(await manticore.QueryAsync<JsonObject>($"SELECT id, title FROM {Table:name}"));
        Assert.Equal(ticket.Id, (long)json["id"]!);
    }

    [ManticoreFact]
    public async Task ASearchPagesFiltersRanksAndHighlights()
    {
        await manticore.ReplaceManyAsync(Table, Enumerable.Range(1, 1500).Select(i => new Ticket { Id = i, Title = $"invoice n{i}", Amount = i % 2 }));

        var deep = await manticore.SearchAsync<Ticket>(new ManticoreQuery(Table)
        {
            Match = "@title invoice", OrderBy = "id ASC", Offset = 1200, Limit = 2, Highlight = ["title"],
        });
        var filtered = await manticore.SearchAsync<Ticket>(new ManticoreQuery(Table) { Where = { $"amount = {1}" }, Limit = 1 });

        Assert.Equal([1201, 1202], deep.Items.Select(t => t.Id));
        Assert.Equal("<b>invoice</b> n1201", deep.Items[0].TitleHighlight);
        Assert.Equal((1500, 750), (deep.Total, filtered.Total));
        Assert.Equal(new Stats(1500, 1500), Assert.Single(await manticore.QueryAsync<Stats>(
            $"SELECT COUNT(*) AS count, MAX(id) AS largest FROM {Table:name}")));
    }

    /// <summary>The injection test: hostile text must come back unchanged and must find exactly itself.</summary>
    [ManticoreFact]
    public async Task HostileTextIsOnlyEverData()
    {
        string[] pieces = ["'", "\\", "\"", "\\'", "/3", "~2", "@title", "@nope", "MAYBE", "NEAR/2", "ZONE:(a)", "SENTENCE", "REGEX(/a/)",
            "(", ")", "|", "-", "--", "!", "^", "$", "=", "<<", "*", "?", "%", "&", ";", "#", "/*", "*/", "\n", "\t", "OR 1=1", "x", "y1", " ", "{0}", "é"];
        var random = new Random(42);
        for (var id = 1; id <= 400; id++)
        {
            var text = new StringBuilder($"marker{id} ");
            for (var i = random.Next(1, 9); i > 0; i--) text.Append(pieces[random.Next(pieces.Length)]).Append(random.Next(2) == 0 ? " " : "");
            var title = text.ToString();
            await manticore.ReplaceAsync(Table, new Ticket { Id = id, Title = title });
            await manticore.ExecuteAsync($"UPDATE {Table:name} SET status = {title} WHERE id = {id}");

            var found = await manticore.QueryAsync<JsonObject>(
                $"SELECT id, title, status FROM {Table:name} WHERE status = {title} AND MATCH({Manticore.EscapeMatch(title)})");

            var row = Assert.Single(found);
            Assert.Equal(((long)id, title, title), ((long)row["id"]!, (string?)row["title"], (string?)row["status"]));
        }
    }

    [ManticoreFact]
    public async Task UpdateAndDeleteReportWhatTheyChanged()
    {
        await manticore.ReplaceManyAsync(Table, [new Ticket { Id = 1, Title = "a", Amount = 5 }, new Ticket { Id = 2, Title = "b" }]);

        Assert.True(await manticore.UpdateAsync(Table, 1, new { Status = Status.Closed, Amount = -7L }));
        Assert.False(await manticore.UpdateAsync(Table, 99, new { Amount = 1 }));
        var full = await Assert.ThrowsAsync<ManticoreException>(() => manticore.UpdateAsync(Table, 1, new { Title = "x" }));
        Assert.Contains("full-text field", full.Message);

        var updated = Assert.Single(await manticore.QueryAsync<Ticket>($"SELECT * FROM {Table:name} WHERE id = {1}"));
        Assert.Equal(("a", Status.Closed, -7), (updated.Title, updated.Status, updated.Amount));
        Assert.Equal(2, await manticore.DeleteAsync(Table, [1, 2, 99]));
        Assert.Equal(0, await manticore.DeleteAsync(Table, []));
    }

    [ManticoreFact]
    public async Task ABulkReplaceWritesTheGoodDocumentsAndNamesTheBadOnes()
    {
        var documents = Enumerable.Range(1, 50).Select(i => new Unmapped(i, "t", i is 7 or 31 ? "x" : null)).ToList();

        var ex = await Assert.ThrowsAsync<ManticoreBulkException>(() => manticore.ReplaceManyAsync(Table, documents));

        Assert.Equal([documents[6], documents[30]], ex.Failures.Select(f => f.Document));
        Assert.All(ex.Failures, f => Assert.Contains("nope", f.Error));
        Assert.Equal(48, (await manticore.SearchAsync<Unmapped>(new ManticoreQuery(Table) { Limit = 1 })).Total);
    }

    /// <summary>Manticore answers a bad batch before reading all of it, and then resets the connection.</summary>
    [ManticoreFact]
    public async Task ABadDocumentInALargeBatchIsNotAnOutage()
    {
        var title = string.Concat(Enumerable.Repeat("word ", 1600));
        var documents = Enumerable.Range(1, 1000).Select(i => new Unmapped(i, title, i == 1 ? "x" : null)).ToList();

        var ex = await Assert.ThrowsAsync<ManticoreBulkException>(() => manticore.ReplaceManyAsync(Table, documents));

        Assert.Same(documents[0], Assert.Single(ex.Failures).Document);
        Assert.Equal(999, (await manticore.SearchAsync<JsonObject>(new ManticoreQuery(Table) { Columns = "id", Limit = 1 })).Total);
    }

    [ManticoreFact]
    public async Task EnsureTableAddsMissingColumnsOnceAcrossReplicas()
    {
        Assert.False(await manticore.EnsureTableAsync(Table, columns));

        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ =>
            manticore.EnsureTableAsync(Table, [.. columns, ("customerId", "string")])));

        Assert.Single(results, true);
        await Assert.ThrowsAsync<ManticoreException>(() => manticore.EnsureTableAsync(Table, [("broken", "nonsense")]));
    }

    [ManticoreFact]
    public async Task ReplacingIntoAMissingTableFailsInsteadOfCreatingIt()
        => await Assert.ThrowsAsync<ManticoreBulkException>(() => manticore.ReplaceAsync("cloops_test_missing", new Unmapped(1, "a", null)));
}
