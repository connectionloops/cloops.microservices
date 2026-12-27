using GrowthBook.Evaluation;
using GrowthBook.MultiUser;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;

namespace CLOOPS.microservices;

/// <summary>
/// Evaluates flags against the definitions <see cref="FeatureFlagRefresher"/> keeps in memory.
/// </summary>
internal sealed class GrowthBookFeatureFlags(GrowthBookClient client) : IFeatureFlags
{
    // GrowthBook attribute names are case-sensitive and camelCase; C# properties usually are not.
    private static readonly JsonSerializer camelCase = JsonSerializer.Create(new JsonSerializerSettings
    {
        ContractResolver = new DefaultContractResolver { NamingStrategy = new CamelCaseNamingStrategy() }
    });

    public bool IsOn(string key, object? attributes = null) => client.IsOn(key, ToUser(attributes));

    public T Get<T>(string key, T defaultValue, object? attributes = null) =>
        client.GetFeature(key, defaultValue, ToUser(attributes));

    private static UserContext ToUser(object? attributes) => new() { Attributes = ToJson(attributes) };

    private static JObject ToJson(object? attributes)
    {
        if (attributes is null)
        {
            return [];
        }

        var token = attributes as JToken ?? JToken.FromObject(attributes, camelCase);
        return token as JObject ?? new JObject { ["id"] = token.ToString() };
    }
}
