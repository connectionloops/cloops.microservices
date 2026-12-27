using System.Data.Common;
using System.Text.Json.Nodes;

namespace CLOOPS.microservices;

/// <summary>Maps a row to a <see cref="JsonObject"/>, parsing text columns that hold a JSON object or array.</summary>
internal static class JsonRowMapper
{
    internal static Func<DbDataReader, JsonObject> For(DbDataReader reader)
    {
        var names = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToArray();
        return row =>
        {
            var json = new JsonObject();
            for (var i = 0; i < names.Length; i++)
            {
                json.Add(names[i], ToNode(row.GetValue(i)));
            }
            return json;
        };
    }

    private static JsonNode? ToNode(object value) => value switch
    {
        DBNull => null,
        string text when LooksLikeJson(text) => JsonNode.Parse(text),
        _ => JsonValue.Create(value),
    };

    private static bool LooksLikeJson(string text) => text is ['{', .., '}'] or ['[', .., ']'];
}
