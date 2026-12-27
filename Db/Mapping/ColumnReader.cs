using System.Data.Common;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CLOOPS.microservices;

/// <summary>Reads one column as a .NET type, choosing the cheapest way once per result set instead of once per row.</summary>
internal static class ColumnReader
{
    private static readonly HashSet<Type> temporalTypes =
        [typeof(DateTime), typeof(DateTimeOffset), typeof(DateOnly), typeof(TimeOnly), typeof(TimeSpan)];

    /// <summary>Whether a type holds one column value, as opposed to an object with a property per column.</summary>
    internal static bool IsSingleValue(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type.IsPrimitive || type.IsEnum || temporalTypes.Contains(type)
            || type == typeof(string) || type == typeof(decimal) || type == typeof(Guid)
            || type == typeof(byte[]) || type == typeof(object);
    }

    internal static Func<DbDataReader, int, T?> For<T>(Type columnType) =>
        typeof(T) == typeof(object)
            ? ReadConverted<T>
            : MethodFor(typeof(T), columnType).CreateDelegate<Func<DbDataReader, int, T?>>();

    /// <summary>As <see cref="For{T}"/>, but rounds fractions to an integer <typeparamref name="T"/>, as scalar queries always have.</summary>
    internal static Func<DbDataReader, int, T?> ForScalar<T>(Type columnType)
    {
        var read = For<T>(columnType);
        return read.Method.Name == nameof(ReadConverted) ? ReadRounded<T> : read;
    }

    /// <summary>The method that reads a column of <paramref name="columnType"/> as <paramref name="target"/>.</summary>
    internal static MethodInfo MethodFor(Type target, Type columnType)
    {
        var underlying = Nullable.GetUnderlyingType(target);
        var type = underlying ?? target;
        // Drivers disagree on DateTime to DateTimeOffset and back, so those two go through ValueConverter.
        var isNative = type == columnType || (temporalTypes.Contains(type) && temporalTypes.Contains(columnType)
            && !(type == typeof(DateTimeOffset) && columnType == typeof(DateTime))
            && !(type == typeof(DateTime) && columnType == typeof(DateTimeOffset)));

        // An object property has always received parsed JSON, not the raw value.
        var (name, argument) =
            !IsSingleValue(type) || type == typeof(object) ? (nameof(ReadJson), target)
            : !isNative ? (nameof(ReadConverted), target)
            : underlying != null ? (nameof(ReadNullable), underlying)
            : (nameof(Read), target);
        return typeof(ColumnReader).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)!.MakeGenericMethod(argument);
    }

    internal static T? Read<T>(DbDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? default : reader.GetFieldValue<T>(ordinal);

    internal static T? ReadNullable<T>(DbDataReader reader, int ordinal) where T : struct =>
        reader.IsDBNull(ordinal) ? null : reader.GetFieldValue<T>(ordinal);

    internal static T? ReadConverted<T>(DbDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? default : ValueConverter.To<T>(reader.GetValue(ordinal), roundFractions: false);

    internal static T? ReadRounded<T>(DbDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? default : ValueConverter.To<T>(reader.GetValue(ordinal), roundFractions: true);

    /// <summary>NULL becomes an empty list or object, except for <see cref="JsonObject"/>.</summary>
    internal static T? ReadJson<T>(DbDataReader reader, int ordinal)
    {
        if (!reader.IsDBNull(ordinal))
        {
            var value = reader.GetValue(ordinal);
            return JsonSerializer.Deserialize<T>(value as string ?? JsonSerializer.Serialize(value), BaseUtil.JsonSerializerOptions);
        }
        if (typeof(T) == typeof(JsonObject))
        {
            return default;
        }
        var isList = typeof(T).IsArray || (typeof(T).IsGenericType && typeof(T).GetGenericTypeDefinition() == typeof(List<>));
        return JsonSerializer.Deserialize<T>(isList ? "[]" : "{}", BaseUtil.JsonSerializerOptions);
    }
}
