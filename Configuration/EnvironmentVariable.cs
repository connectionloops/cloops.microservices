using System.Globalization;
using System.Numerics;

namespace CLOOPS.microservices;

/// <summary>Reads environment variables: unset or empty means the fallback, and an invalid value stops startup.</summary>
internal static class EnvironmentVariable
{
    internal static bool ReadFlag(string name, bool fallback) =>
        Environment.GetEnvironmentVariable(name)?.Trim().ToLowerInvariant() switch
        {
            null or "" => fallback,
            "true" or "1" => true,
            "false" or "0" => false,
            _ => throw new InvalidOperationException($"{name} must be true, false, 1 or 0."),
        };

    internal static T ReadNumber<T>(string name, T fallback) where T : IBinaryInteger<T>, IMinMaxValue<T>
    {
        var text = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(text))
        {
            return fallback;
        }

        return T.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : throw new InvalidOperationException($"{name} must be a whole number from {T.MinValue} to {T.MaxValue}.");
    }
}
