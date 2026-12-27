using System.Collections;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CLOOPS.microservices;

/// <summary>
/// Builds SQL text. Manticore's HTTP API has no bound parameters, so <see cref="Literal"/> is the injection boundary.
/// </summary>
internal static partial class ManticoreSql
{
    private const int DefaultMaxMatches = 1000;

    /// <summary>Renders an interpolated statement with every value as an escaped literal.</summary>
    public static string Render(FormattableString sql)
    {
        ThrowIfValueInsideQuotes(sql.Format);
        return string.Format(new Formatter(), sql.Format, sql.GetArguments());
    }

    public static string Search(ManticoreQuery search)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(search.Offset);
        ArgumentOutOfRangeException.ThrowIfNegative(search.Limit);

        var filters = search.Where.ConvertAll(filter => $"({Render(filter)})");
        if (!string.IsNullOrWhiteSpace(search.Match)) filters.Insert(0, $"MATCH({Literal(search.Match)})");

        var sql = new StringBuilder($"SELECT {search.Columns}");
        foreach (var column in search.Highlight) sql.Append($", HIGHLIGHT({{}}, '{Name(column)}') AS {column}_highlight");
        sql.Append($" FROM {Name(search.Table)}");
        if (filters.Count > 0) sql.Append(" WHERE ").AppendJoin(" AND ", filters);
        if (search.OrderBy is not null) sql.Append($" ORDER BY {search.OrderBy}");

        // Rows past max_matches silently come back empty, and without cutoff=0 the total can stop at the page size.
        var maxMatches = Math.Max(DefaultMaxMatches, (long)search.Offset + search.Limit);
        sql.Append(CultureInfo.InvariantCulture, $" LIMIT {search.Offset}, {search.Limit} OPTION cutoff=0, max_matches={maxMatches}");
        if (search.Options is not null) sql.Append($", {search.Options}");
        return sql.ToString();
    }

    /// <summary>Returns a table or column name unchanged, or throws when it is not a plain identifier.</summary>
    public static string Name(string name) => PlainIdentifier().IsMatch(name)
        ? name
        : throw new ArgumentException($"'{name}' is not a valid Manticore table or column name.");

    /// <summary>
    /// Backslash-escapes full-text operators, including the upper-case word operators. Wildcards become spaces,
    /// because Manticore still applies them when escaped on tables with <c>min_infix_len</c>.
    /// </summary>
    public static string EscapeMatch(string text)
        => MatchOperator().Replace(text, match => match.Value is "*" or "?" or "%" ? " " : $@"\{match.Value}");

    internal static string Literal(object? value) => value switch
    {
        string s => Quote(s),
        bool b => b ? "1" : "0",
        DateTime or DateTimeOffset => ManticoreJson.ToUnixSeconds(value).ToString(CultureInfo.InvariantCulture),
        Enum => Quote(JsonSerializer.SerializeToElement(value, value.GetType(), ManticoreJson.Options).ToString()),
        Guid or char => Quote(value.ToString()!),
        float f when !float.IsFinite(f) => throw new ArgumentException("Manticore has no literal for NaN or infinity."),
        double d when !double.IsFinite(d) => throw new ArgumentException("Manticore has no literal for NaN or infinity."),
        sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal
            => ((IFormattable)value).ToString(null, CultureInfo.InvariantCulture),
        IEnumerable list => List(list),
        null => throw new ArgumentException("Manticore has no NULL. Leave the condition or column out."),
        _ => throw new ArgumentException($"{value.GetType()} cannot be used as a Manticore SQL value."),
    };

    private static string List(IEnumerable values)
    {
        var literals = string.Join(", ", values.Cast<object?>().Select(Literal));
        return literals.Length > 0 ? literals : throw new ArgumentException("Manticore does not accept an empty IN list.");
    }

    // Manticore wants \' and rejects the ANSI '' form. A raw NUL would end the statement early.
    private static string Quote(string value)
        => $"'{value.Replace(@"\", @"\\").Replace("'", @"\'").Replace('\0', ' ')}'";

    private static void ThrowIfValueInsideQuotes(string format)
    {
        var quoted = false;
        for (var i = 0; i < format.Length; i++)
        {
            if (format[i] == '\\') i++;
            else if (format[i] == '\'') quoted = !quoted;
            else if (format[i] == '{' && format[i + 1] == '{') i++;
            else if (format[i] == '{' && quoted)
                throw new ArgumentException($"Remove the quotes around the value in: {format}. Values are quoted for you; build a MATCH expression as one value.");
        }
    }

    /// <summary>Renders <c>{value}</c> as a literal and <c>{table:name}</c> as an identifier.</summary>
    private sealed class Formatter : IFormatProvider, ICustomFormatter
    {
        public object? GetFormat(Type? type) => type == typeof(ICustomFormatter) ? this : null;

        public string Format(string? format, object? arg, IFormatProvider? provider) => format switch
        {
            null or "" => Literal(arg),
            "name" => Name($"{arg}"),
            _ => throw new ArgumentException($"Unknown format ':{format}'. Use {{value}} or {{table:name}}."),
        };
    }

    [GeneratedRegex(@"\A[A-Za-z_][A-Za-z0-9_]*\z")]
    private static partial Regex PlainIdentifier();

    [GeneratedRegex(@"[\\()|\-!@~""&/^$=<>*?%:\[\]{}']|\b(?:MAYBE|NEAR|NOTNEAR|SENTENCE|PARAGRAPH|ZONE|ZONESPAN|REGEX)\b")]
    private static partial Regex MatchOperator();
}
