using System.Diagnostics;
using NATS.Jwt;
using NATS.NKeys;
using Xunit;

namespace cloops.microservices.sdk.Tests;

/// <summary>
/// A throwaway nats-server in operator mode that trusts one generated account, with a WebSocket port for "browsers".
/// </summary>
internal sealed class JwtNatsServer : IAsyncDisposable
{
    private const string Image = "nats:2.14";

    private readonly string container = $"cloops-flags-jwt-{Guid.NewGuid():N}";
    private readonly KeyPair signingKey = KeyPair.CreatePair(PrefixByte.Account);
    private readonly KeyPair account = KeyPair.CreatePair(PrefixByte.Account);

    /// <summary>The container CLI that has the image, or null.</summary>
    internal static string? Cli { get; } =
        Array.Find(["docker", "podman"], cli => Execute(cli, "image", "inspect", Image).ExitCode == 0);

    internal string SigningSeed => signingKey.GetSeed();

    internal string AccountPublicKey => account.GetPublicKey();

    internal string WebSocketUrl { get; private set; } = "";

    internal static async Task<JwtNatsServer> StartAsync()
    {
        var server = new JwtNatsServer();
        var config = Path.GetTempFileName();
        await File.WriteAllTextAsync(config, server.BuildConfig());
        Run("create", "--name", server.container, "-p", "127.0.0.1::8080", Image, "-c", "/jwt.conf");
        Run("cp", config, $"{server.container}:/jwt.conf");
        File.Delete(config);
        Run("start", server.container);
        server.WebSocketUrl = $"ws://{Run("port", server.container, "8080/tcp").Trim()}";
        return server;
    }

    public ValueTask DisposeAsync()
    {
        Execute(Cli!, "rm", "-f", container);
        return ValueTask.CompletedTask;
    }

    private string BuildConfig()
    {
        var operatorKey = KeyPair.CreatePair(PrefixByte.Operator);
        var operatorJwt = NatsJwt.EncodeOperatorClaims(NatsJwt.NewOperatorClaims(operatorKey.GetPublicKey()), operatorKey);

        var claims = NatsJwt.NewAccountClaims(AccountPublicKey);
        claims.Account.SigningKeys = [signingKey.GetPublicKey()];
        claims.Account.Limits.MemoryStorage = -1; // JetStream is off for an account without storage.
        claims.Account.Limits.Streams = -1;
        var accountJwt = NatsJwt.EncodeAccountClaims(claims, operatorKey);

        // JetStream refuses to start in operator mode without a system account.
        var systemKey = KeyPair.CreatePair(PrefixByte.Account).GetPublicKey();
        var systemJwt = NatsJwt.EncodeAccountClaims(NatsJwt.NewAccountClaims(systemKey), operatorKey);

        return $$"""
            operator: {{operatorJwt}}
            resolver: MEMORY
            resolver_preload: { {{AccountPublicKey}}: {{accountJwt}}, {{systemKey}}: {{systemJwt}} }
            system_account: {{systemKey}}
            jetstream { store_dir: /jetstream }
            websocket { port: 8080, no_tls: true }
            """;
    }

    private static string Run(params string[] args)
    {
        var (exitCode, output) = Execute(Cli!, args);
        return exitCode == 0 ? output : throw new InvalidOperationException($"{Cli} {args[0]} failed: {output}");
    }

    private static (int ExitCode, string Output) Execute(string cli, params string[] args)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(cli, args)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true
            })!;
            var error = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            return (process.ExitCode, process.ExitCode == 0 ? output : error.Result);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            return (-1, ex.Message);
        }
    }
}

/// <summary>
/// Skips when docker or the nats image is not on this machine.
/// </summary>
public sealed class JwtNatsFactAttribute : FactAttribute
{
    /// <summary>Creates the attribute.</summary>
    public JwtNatsFactAttribute()
    {
        if (JwtNatsServer.Cli is null)
        {
            Skip = "Needs docker or podman with the nats:2.14 image.";
        }
    }
}

/// <summary>
/// The <see cref="TheoryAttribute"/> form of <see cref="JwtNatsFactAttribute"/>.
/// </summary>
public sealed class JwtNatsTheoryAttribute : TheoryAttribute
{
    /// <summary>Creates the attribute.</summary>
    public JwtNatsTheoryAttribute() => Skip = new JwtNatsFactAttribute().Skip;
}
