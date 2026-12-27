public partial class BaseAppSettings
{
    /// <summary>
    /// Gets the seed of the NATS account signing key. Secret: it can mint any user in the account.
    /// </summary>
    public string NatsAccountSigningSeed { get; init; } = Environment.GetEnvironmentVariable("NATS_ACCOUNT_SIGNING_SEED") ?? "";

    /// <summary>
    /// Gets the public key of the main NATS account that minted users belong to.
    /// </summary>
    public string NatsAccountPublicKey { get; init; } = Environment.GetEnvironmentVariable("NATS_ACCOUNT_PUBLIC_KEY") ?? "";
}
