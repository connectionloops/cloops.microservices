using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using CLOOPS.microservices;
using Xunit;

namespace cloops.microservices.sdk.Tests;

public class ManticoreSqlTests
{
    private enum Status { Open, [JsonStringEnumMemberName("in-progress")] InProgress }

    public static TheoryData<object, string> Literals => new()
    {
        { "it's", @"'it\'s'" },
        { @"back\slash", @"'back\\slash'" },
        { @"\' OR 1=1 --", @"'\\\' OR 1=1 --'" },
        { "a\0b\n", "'a b\n'" },
        { "@x {0}", "'@x {0}'" },
        { long.MaxValue, "9223372036854775807" },
        { -1.5, "-1.5" },
        { 0.1f, "0.1" },
        { true, "1" },
        { Status.Open, "'Open'" },
        { Status.InProgress, "'in-progress'" },
        { new[] { "a'", "b" }, @"'a\'', 'b'" },
        { new List<long> { 1, 2 }, "1, 2" },
        { new DateTime(2026, 1, 2, 3, 4, 5), "1767323045" },
        { new DateTimeOffset(2026, 1, 2, 5, 4, 5, TimeSpan.FromHours(2)), "1767323045" },
    };

    [Theory]
    [MemberData(nameof(Literals))]
    public void ValuesBecomeEscapedLiterals(object value, string expected)
        => Assert.Equal($"x = {expected}", ManticoreSql.Render($"x = {value}"));

    [Fact]
    public void NumbersIgnoreTheCurrentCulture()
    {
        var culture = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = new("de-DE");
            Assert.Equal("1.5", ManticoreSql.Render($"{1.5}"));
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = culture;
        }
    }

    [Fact]
    public void ValuesWithNoSafeLiteralAreRefused()
    {
        Assert.Throws<ArgumentException>(() => ManticoreSql.Render($"x = {null}"));
        Assert.Throws<ArgumentException>(() => ManticoreSql.Render($"x = {double.NaN}"));
        Assert.Throws<ArgumentException>(() => ManticoreSql.Render($"x IN ({Array.Empty<int>()})"));
        Assert.Throws<ArgumentException>(() => ManticoreSql.Render($"x = {new object()}"));
        Assert.Throws<ArgumentException>(() => ManticoreSql.Render($"x = {1.5:N2}"));
    }

    [Fact]
    public void ANameIsCheckedInsteadOfQuoted()
    {
        Assert.Equal("SELECT * FROM t1", ManticoreSql.Render($"SELECT * FROM {"t1":name}"));
        Assert.Throws<ArgumentException>(() => ManticoreSql.Render($"SELECT * FROM {"t1; DROP TABLE x":name}"));
    }

    [Theory]
    [InlineData("s = '{0}'")]
    [InlineData("MATCH('@title {0}')")]
    [InlineData(@"s = 'it\'s {0}'")]
    [InlineData("s = '{{' AND t = '{0}'")]
    public void AValueInsideQuotesIsRefused(string format)
        => Assert.Throws<ArgumentException>(() => ManticoreSql.Render(FormattableStringFactory.Create(format, "x")));

    [Fact]
    public void QuotedTextNextToAValueIsAllowed()
        => Assert.Equal(@"a = '{it\'s}' AND b = 'x'", ManticoreSql.Render($@"a = '{{it\'s}}' AND b = {"x"}"));

    [Theory]
    [InlineData("plain words", "plain words")]
    [InlineData("a-b @title \"x\"/2", @"a\-b \@title \""x\""\/2")]
    [InlineData(@"a\b", @"a\\b")]
    [InlineData("a MAYBE b", @"a \MAYBE b")]
    [InlineData("what? 50% a*b", "what  50  a b")]
    [InlineData("MAYBES maybe", "MAYBES maybe")]
    public void MatchOperatorsAreEscaped(string text, string expected)
        => Assert.Equal(expected, Manticore.EscapeMatch(text));

    [Fact]
    public void ASearchCombinesAllItsParts()
    {
        var search = new ManticoreQuery("tickets")
        {
            Match = "@title it's",
            Where = { $"customer_id = {"c'1"} OR shared = {true}", $"status IN ({new[] { "OPEN", "WIP" }})" },
            Highlight = ["title"],
            OrderBy = "WEIGHT() DESC, id DESC",
            Offset = 1990,
            Limit = 20,
            Options = "field_weights=(title=3)",
        };

        Assert.Equal(
            @"SELECT *, HIGHLIGHT({}, 'title') AS title_highlight FROM tickets WHERE MATCH('@title it\'s')" +
            @" AND (customer_id = 'c\'1' OR shared = 1) AND (status IN ('OPEN', 'WIP')) ORDER BY WEIGHT() DESC, id DESC" +
            " LIMIT 1990, 20 OPTION cutoff=0, max_matches=2010, field_weights=(title=3)",
            ManticoreSql.Search(search));
    }

    [Fact]
    public void AnEmptySearchReturnsTheFirstPage()
        => Assert.Equal("SELECT * FROM t LIMIT 0, 20 OPTION cutoff=0, max_matches=1000", ManticoreSql.Search(new ManticoreQuery("t") { Match = " " }));

    [Theory]
    [InlineData("t; DROP TABLE x")]
    [InlineData("t\n")]
    [InlineData("")]
    public void ANameMustBeAPlainIdentifier(string name)
        => Assert.Throws<ArgumentException>(() => ManticoreSql.Search(new ManticoreQuery(name)));
}
