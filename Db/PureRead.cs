using System.Text.RegularExpressions;

namespace CLOOPS.microservices;

/// <summary>
/// Recognises queries that are safe to cancel: a single SELECT without any word that could write. It does not parse,
/// so such a word in a string or comment also counts; that only costs reading the remaining rows.
/// </summary>
internal static partial class PureRead
{
    internal static bool IsMatch(string query) => SingleSelect().IsMatch(query) && !WritingWord().IsMatch(query);

    // Leading comments, then one statement. The (?>...) groups never backtrack, so long queries take linear time.
    [GeneratedRegex(
        @"^(?>(?:\s|--[^\r\n]*|/\*(?>(?:(?!\*/|/\*).)*)\*/)*)(SELECT|WITH)\b(?>[^;]*)(?:;\s*)?\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex SingleSelect();

    // T-SQL needs no semicolon between statements, nor a space after a number (1=1UPDATE), so keywords count anywhere.
    [GeneratedRegex(
        @"(?<![A-Za-z_])(INSERT|UPDATE|DELETE|MERGE|INTO|TRUNCATE|EXEC|EXECUTE|CALL|CREATE|ALTER|DROP|GRANT|REVOKE|DENY|BEGIN|COMMIT|SEND|RECEIVE|BULK|BACKUP|RESTORE|DBCC|KILL|WRITETEXT|UPDATETEXT|OPENQUERY|OPENROWSET)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WritingWord();
}
