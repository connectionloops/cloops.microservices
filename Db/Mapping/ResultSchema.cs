using System.Data.Common;

namespace CLOOPS.microservices;

/// <summary>The column names and types of a result set, compared by value so it can key the mapper cache.</summary>
internal readonly struct ResultSchema : IEquatable<ResultSchema>
{
    private readonly int _hash;

    private ResultSchema((string Name, Type Type)[] columns)
    {
        Columns = columns;
        var hash = new HashCode();
        foreach (var column in columns)
        {
            hash.Add(column);
        }
        _hash = hash.ToHashCode();
    }

    internal (string Name, Type Type)[] Columns { get; }

    internal static ResultSchema Of(DbDataReader reader)
    {
        var columns = new (string, Type)[reader.FieldCount];
        for (var i = 0; i < columns.Length; i++)
        {
            columns[i] = (reader.GetName(i), reader.GetFieldType(i));
        }
        return new ResultSchema(columns);
    }

    public bool Equals(ResultSchema other) => _hash == other._hash && Columns.AsSpan().SequenceEqual(other.Columns);

    public override bool Equals(object? obj) => obj is ResultSchema other && Equals(other);

    public override int GetHashCode() => _hash;
}
