namespace CLOOPS.microservices;

/// <summary>
/// A search on one table. <see cref="Columns"/>, <see cref="OrderBy"/> and <see cref="Options"/> are plain SQL:
/// never build them from user input.
/// </summary>
/// <param name="table">The table to search.</param>
public sealed class ManticoreQuery(string table)
{
    /// <summary>The table to search.</summary>
    public string Table { get; } = table;

    /// <summary>
    /// Full-text expression, for example <c>$"@title {Manticore.EscapeMatch(text)}"</c>. Empty matches every document.
    /// </summary>
    public string? Match { get; init; }

    /// <summary>Attribute filters, joined with <c>AND</c>. Each <c>{value}</c> is escaped.</summary>
    public List<FormattableString> Where { get; init; } = [];

    /// <summary>Columns to return.</summary>
    public string Columns { get; init; } = "*";

    /// <summary>Text columns to highlight. <c>title</c> is returned as <c>title_highlight</c>. The markup is not HTML-encoded.</summary>
    public IReadOnlyList<string> Highlight { get; init; } = [];

    /// <summary>Sort order, for example <c>WEIGHT() DESC, id DESC</c>. End with <c>id</c> so that pages never overlap.</summary>
    public string? OrderBy { get; init; }

    /// <summary>Rows to skip.</summary>
    public int Offset { get; init; }

    /// <summary>Maximum rows to return.</summary>
    public int Limit { get; init; } = 20;

    /// <summary>
    /// Extra query options, for example <c>field_weights=(title=3)</c>. <c>max_matches</c> and <c>cutoff</c> are already set.
    /// </summary>
    public string? Options { get; init; }
}

/// <summary>One page of search results.</summary>
/// <param name="Items">The rows on this page.</param>
/// <param name="Total">All matches, not only those on this page.</param>
public sealed record ManticorePage<T>(IReadOnlyList<T> Items, long Total);
