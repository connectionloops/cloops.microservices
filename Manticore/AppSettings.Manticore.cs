public partial class BaseAppSettings
{
    /// <summary>Manticore HTTP URL, for example <c>http://localhost:9308</c>. Manticore is off when empty.</summary>
    public string ManticoreEndpoint { get; init; } = Environment.GetEnvironmentVariable("MANTICORE_URL") ?? "";
}
