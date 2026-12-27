using System.Data;
using Microsoft.Data.SqlClient;

namespace CLOOPS.microservices;

public partial class DB
{
    private const int MaxInlineNVarChar = 4000;
    private const int MaxInlineVarBinary = 8000;
    private const int MaxSize = -1;

    /// <summary>
    /// Creates parameters from name-value tuples. They work on both SQL Server and PostgreSQL.
    /// </summary>
    /// <remarks>
    /// SQL Server specifics, all of which the caller can overwrite on the returned array:
    /// <list type="bullet">
    /// <item><see cref="DateTime"/> is bound as <c>datetime2(7)</c>. SqlClient would infer legacy <c>datetime</c>,
    /// whose 3.33 ms resolution corrupts inserts and shifts <c>WHERE</c> boundaries.</item>
    /// <item>Strings and byte arrays get one of two sizes (4000 or 8000, then MAX), because every distinct size
    /// compiles and caches its own query plan. If you change <c>Value</c> or <c>SqlDbType</c> afterwards, set
    /// <c>Size</c> too: a longer value is otherwise cut off silently.</item>
    /// <item>A <c>null</c> has no type and is sent as <c>nvarchar</c>, which <c>varbinary</c> columns reject; pass
    /// <see cref="System.Data.SqlTypes.SqlBinary.Null"/> for those.</item>
    /// </list>
    /// </remarks>
    /// <param name="sqlParams">Tuples of parameter name and value.</param>
    /// <returns>One <see cref="SqlParameter"/> per tuple.</returns>
    public static SqlParameter[] pars(params (string, object?)[] sqlParams) =>
        Array.ConvertAll(sqlParams, pair => CreateParameter(pair.Item1, pair.Item2));

    private static SqlParameter CreateParameter(string name, object? value)
    {
        var parameter = new SqlParameter(name, value ?? DBNull.Value);
        switch (value)
        {
            case DateTime:
                parameter.SqlDbType = SqlDbType.DateTime2;
                break;
            case string text:
                parameter.Size = text.Length <= MaxInlineNVarChar ? MaxInlineNVarChar : MaxSize;
                break;
            case byte[] bytes:
                parameter.Size = bytes.Length <= MaxInlineVarBinary ? MaxInlineVarBinary : MaxSize;
                break;
        }
        return parameter;
    }
}
