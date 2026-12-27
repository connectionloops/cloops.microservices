using System.Text.RegularExpressions;
using Npgsql;

namespace CLOOPS.microservices;

/// <summary>Converts a libpq <c>postgres://user:password@host:port/database?option=value</c> URI, which Npgsql does not accept.</summary>
internal static partial class PostgresUri
{
    // libpq options whose Npgsql name is more than a change of case. Others are passed on under their own name.
    private static readonly Dictionary<string, string> optionNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["sslrootcert"] = "Root Certificate",
        ["sslcert"] = "SSL Certificate",
        ["sslkey"] = "SSL Key",
        ["application_name"] = "Application Name",
        ["connect_timeout"] = "Timeout",
        ["target_session_attrs"] = "Target Session Attributes",
        ["channel_binding"] = "Channel Binding",
    };

    internal static bool IsMatch(string connectionString) => Scheme().IsMatch(connectionString);

    internal static NpgsqlConnectionStringBuilder Parse(string uri)
    {
        var match = Shape().Match(uri.Trim());
        if (!match.Success)
        {
            throw new FormatException();
        }

        var settings = new NpgsqlConnectionStringBuilder();
        SetHost(settings, match.Groups["host"].Value);
        SetIfPresent("Username", Decode(match.Groups["user"].Value));
        SetIfPresent("Password", Decode(match.Groups["password"].Value));
        SetIfPresent("Database", Decode(match.Groups["database"].Value));
        foreach (var option in match.Groups["options"].Value.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            if (option.Split('=', 2) is not [var rawName, var rawValue])
            {
                throw new FormatException();
            }
            var (name, value) = (Decode(rawName), Decode(rawValue));
            SetIfPresent(
                optionNames.GetValueOrDefault(name, name),
                name.Equals("sslmode", StringComparison.OrdinalIgnoreCase) ? value.Replace("-", "") : value);
        }
        return settings;

        void SetIfPresent(string key, string value)
        {
            if (value.Length > 0)
            {
                settings[key] = value;
            }
        }
    }

    // Npgsql takes several hosts with their ports as one list, but a single host's port as its own setting.
    private static void SetHost(NpgsqlConnectionStringBuilder settings, string host)
    {
        var single = SingleHost().Match(host);
        settings.Host = single.Success ? single.Groups["name"].Value : host;
        if (single.Groups["port"].Success)
        {
            settings["Port"] = single.Groups["port"].Value;
        }
    }

    private static string Decode(string value) => Uri.UnescapeDataString(value);

    [GeneratedRegex(@"^\s*postgres(ql)?://", RegexOptions.IgnoreCase)]
    private static partial Regex Scheme();

    // Strict about ports and stray '@' and '/': an unescaped one in the password would otherwise move the host.
    [GeneratedRegex(@"^[a-z]+://((?<user>[^:@/?]*)(:(?<password>[^@/?]*))?@)?(?<host>(\[[^\]@/?]+\]|[^:,@/?\[\]]+)(:\d+)?(,(\[[^\]@/?]+\]|[^:,@/?\[\]]+)(:\d+)?)*)(/(?<database>[^@/?]*))?(\?(?<options>[^@]*))?$", RegexOptions.IgnoreCase)]
    private static partial Regex Shape();

    [GeneratedRegex(@"^(\[(?<name>[^\]]+)\]|(?<name>[^:,]+))(:(?<port>\d+))?$")]
    private static partial Regex SingleHost();
}
