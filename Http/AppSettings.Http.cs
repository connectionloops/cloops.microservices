using CLOOPS.microservices;

public partial class BaseAppSettings
{
    /// <summary>Default total timeout, in seconds, of every client from <see cref="IHttpClientFactory"/>. A client's own timeout wins.</summary>
    public int HttpTimeoutSeconds { get; init; } =
        EnvironmentVariable.ReadNumber<ushort>("HTTP_TIMEOUT_SECONDS", 30) is > 0 and var seconds
            ? seconds
            : throw new InvalidOperationException("HTTP_TIMEOUT_SECONDS must be at least 1.");
}
