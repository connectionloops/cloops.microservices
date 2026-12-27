using System.Text.RegularExpressions;

namespace CLOOPS.microservices;

/// <summary>Splits a script into batches the way sqlcmd does: on lines that contain only <c>GO</c>.</summary>
internal static partial class SqlScriptBatches
{
    internal static IEnumerable<string> Split(string script) =>
        GoLine().Split(script).Select(batch => batch.Trim()).Where(batch => batch.Length > 0);

    [GeneratedRegex(@"^[ \t]*GO[ \t]*\r?$", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex GoLine();
}
