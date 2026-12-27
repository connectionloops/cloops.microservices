using System.Data.Common;
using System.Data.SqlTypes;
using Npgsql;

namespace CLOOPS.microservices;

/// <summary>Translates the parameters <see cref="DB.pars"/> creates into Npgsql ones, which infer their type from the value.</summary>
internal static class PostgresParameter
{
    internal static DbParameter From(DbParameter parameter) =>
        parameter as NpgsqlParameter ?? new NpgsqlParameter(parameter.ParameterName, ToPostgres(parameter.Value));

    private static object ToPostgres(object? value) => value switch
    {
        null or INullable { IsNull: true } => DBNull.Value,
        // Npgsql sends Utc as timestamptz and Unspecified as timestamp, but would send Local as a bare timestamp.
        DateTime { Kind: DateTimeKind.Local } local => local.ToUniversalTime(),
        DateTime[] times => Array.ConvertAll(times, time => (DateTime)ToPostgres(time)),
        // timestamptz stores an instant without an offset, and Npgsql refuses any other than zero.
        DateTimeOffset instant => instant.ToUniversalTime(),
        DateTimeOffset[] instants => Array.ConvertAll(instants, instant => instant.ToUniversalTime()),
        Enum number => Convert.ChangeType(number, number.GetTypeCode()),
        Array items when items.GetType().GetElementType()!.IsEnum => ToNumbers(items),
        _ => value,
    };

    private static Array ToNumbers(Array enums)
    {
        var numbers = Array.CreateInstance(Enum.GetUnderlyingType(enums.GetType().GetElementType()!), enums.Length);
        Array.Copy(enums, numbers, enums.Length);
        return numbers;
    }
}
