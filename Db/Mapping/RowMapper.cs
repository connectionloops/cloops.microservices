using System.Collections.Concurrent;
using System.Data.Common;
using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json.Nodes;

namespace CLOOPS.microservices;

/// <summary>
/// Builds the function that turns the current row into a <typeparamref name="T"/>: a single value, a
/// <see cref="JsonObject"/>, or an object whose properties are set by a compiled, cached mapper.
/// </summary>
internal static class RowMapper<T>
{
    // Enough for the queries a service runs; dynamic SQL that keeps changing its columns must not grow it forever.
    internal const int MaxCachedSchemas = 64;

    private static readonly ConcurrentDictionary<ResultSchema, Func<DbDataReader, T>> cache = new();

    internal static int CachedSchemas => cache.Count;

    internal static Func<DbDataReader, T> For(DbDataReader reader)
    {
        if (typeof(T) == typeof(JsonObject))
        {
            return (Func<DbDataReader, T>)(object)JsonRowMapper.For(reader);
        }
        if (ColumnReader.IsSingleValue(typeof(T)))
        {
            return SingleValue(reader);
        }

        var schema = ResultSchema.Of(reader);
        if (cache.TryGetValue(schema, out var mapper))
        {
            return mapper;
        }
        if (cache.Count >= MaxCachedSchemas)
        {
            cache.Clear();
        }
        return cache[schema] = Compile(schema);
    }

    private static Func<DbDataReader, T> SingleValue(DbDataReader reader)
    {
        var ordinal = reader.FieldCount - 1;
        var read = ColumnReader.For<T>(reader.GetFieldType(ordinal));
        // Strings have never been null here: scripts and existing callers rely on NULL arriving as "".
        return typeof(T) == typeof(string)
            ? row => read(row, ordinal) ?? (T)(object)string.Empty
            : row => read(row, ordinal)!;
    }

    private static Func<DbDataReader, T> Compile(ResultSchema schema)
    {
        var reader = Expression.Parameter(typeof(DbDataReader));
        var row = Expression.Variable(typeof(T));
        var body = new List<Expression> { Expression.Assign(row, Expression.New(typeof(T))) };
        foreach (var (ordinal, property) in Bind(schema.Columns))
        {
            var read = ColumnReader.MethodFor(property.PropertyType, schema.Columns[ordinal].Type);
            body.Add(Expression.Assign(
                Expression.Property(row, property),
                Expression.Call(read, reader, Expression.Constant(ordinal))));
        }
        body.Add(row);
        return Expression.Lambda<Func<DbDataReader, T>>(Expression.Block([row], body), reader).Compile();
    }

    /// <summary>Pairs columns with properties, ignoring case; <c>user_id</c> falls back to <c>UserId</c> if no column claims it.</summary>
    private static IEnumerable<(int Ordinal, PropertyInfo Property)> Bind((string Name, Type Type)[] columns)
    {
        var properties = new Dictionary<string, PropertyInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.CanWrite && property.GetIndexParameters().Length == 0)
            {
                properties.TryAdd(property.Name, property);
            }
        }

        var names = columns.Select(column => column.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var ordinal = 0; ordinal < columns.Length; ordinal++)
        {
            var name = columns[ordinal].Name;
            if (properties.TryGetValue(name, out var property)
                || (properties.TryGetValue(name.Replace("_", ""), out property) && !names.Contains(property.Name)))
            {
                yield return (ordinal, property);
            }
        }
    }
}
