using System.ComponentModel;
using System.Globalization;

namespace CLOOPS.microservices;

/// <summary>Converts a column value whose type differs from the one asked for.</summary>
internal static class ValueConverter
{
    internal static T To<T>(object value, bool roundFractions) =>
        value is T typed ? typed : (T)To(value, Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T), roundFractions)!;

    private static object? To(object value, Type type, bool roundFractions)
    {
        if (type.IsEnum)
        {
            return value is string name ? Enum.Parse(type, name, ignoreCase: true) : Enum.ToObject(type, value);
        }
        if (type == typeof(string))
        {
            return Convert.ToString(value, CultureInfo.InvariantCulture);
        }
        // A time without an offset is UTC, as in parameters.
        if (type == typeof(DateTimeOffset) && value is DateTime time)
        {
            return new DateTimeOffset(DateTime.SpecifyKind(time, DateTimeKind.Utc));
        }
        if (type == typeof(DateTime) && value is DateTimeOffset instant)
        {
            return instant.UtcDateTime;
        }
        if (!roundFractions && HasFraction(value) && type != typeof(decimal) && type != typeof(double) && type != typeof(float))
        {
            throw new InvalidCastException($"A column value has a fraction that {type.Name} cannot hold.");
        }
        // Convert.ChangeType cannot parse text into types such as Guid, DateTimeOffset or TimeSpan.
        return value is string text && !typeof(IConvertible).IsAssignableFrom(type)
            ? TypeDescriptor.GetConverter(type).ConvertFromInvariantString(text)
            : Convert.ChangeType(value, type, CultureInfo.InvariantCulture);
    }

    private static bool HasFraction(object value) => value switch
    {
        decimal number => number != decimal.Truncate(number),
        double number => number != Math.Truncate(number),
        float number => number != MathF.Truncate(number),
        _ => false,
    };
}
