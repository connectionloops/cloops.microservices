using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace CLOOPS.microservices;

/// <summary>The SDK's JSON settings, adjusted to how Manticore stores documents.</summary>
internal static class ManticoreJson
{
    public static readonly JsonSerializerOptions Options = Create();

    /// <summary>Dates are stored as unix seconds, in <c>timestamp</c> or <c>bigint</c> columns. Unspecified kinds are UTC.</summary>
    public static long ToUnixSeconds(object date) => date switch
    {
        DateTimeOffset offset => offset.ToUnixTimeSeconds(),
        DateTime { Kind: DateTimeKind.Unspecified } time => ToUnixSeconds(DateTime.SpecifyKind(time, DateTimeKind.Utc)),
        DateTime time => new DateTimeOffset(time).ToUnixTimeSeconds(),
        _ => throw new ArgumentException($"{date.GetType()} is not a date."),
    };

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(BaseUtil.JsonSerializerOptions)
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { MakeIdOptional } },
        };

        // cloops writes 64-bit integers as strings, which would turn numbers inside json columns into text.
        foreach (var converter in options.Converters.Where(c => c is JsonConverter<long> or JsonConverter<ulong>).ToList())
            options.Converters.Remove(converter);

        options.Converters.Add(new UnixSecondsConverter<DateTime>(date => date.UtcDateTime));
        options.Converters.Add(new UnixSecondsConverter<DateTimeOffset>(date => date));
        return options;
    }

    // Manticore returns the id next to the row, not in it, so a "required" Id must not fail deserialization.
    private static void MakeIdOptional(JsonTypeInfo type)
    {
        foreach (var property in type.Properties)
            if (property.Name == "id") property.IsRequired = false;
    }

    private sealed class UnixSecondsConverter<T>(Func<DateTimeOffset, T> convert) : JsonConverter<T> where T : struct
    {
        public override T Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
            => convert(DateTimeOffset.FromUnixTimeSeconds(reader.TokenType == JsonTokenType.String
                ? long.Parse(reader.GetString()!, CultureInfo.InvariantCulture)
                : reader.GetInt64()));

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
            => writer.WriteNumberValue(ToUnixSeconds(value));
    }
}
