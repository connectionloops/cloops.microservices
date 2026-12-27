using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;

namespace CLOOPS.microservices;

public partial class App
{
    private byte[]? restApiSecretBytes;

    private void ValidateProtectedRestEndpointsHaveSecret(RestEndpointRegistry registry)
    {
        if (!registry.Endpoints.Any(e => e.Auth == RestAuth.Required))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(appSettings.RestApiSecret))
        {
            throw new InvalidOperationException("REST endpoint authentication is required by one or more endpoints, but REST_API_SECRET is not configured.");
        }

        restApiSecretBytes = Encoding.UTF8.GetBytes(appSettings.RestApiSecret);
    }

    private bool IsRestRequestAuthorized(HttpContext context)
    {
        var expectedSecretBytes = restApiSecretBytes;
        if (expectedSecretBytes == null)
        {
            return false;
        }

        var providedSecret = GetProvidedRestSecret(context);
        return !string.IsNullOrEmpty(providedSecret) && FixedTimeEquals(providedSecret, expectedSecretBytes);
    }

    private static string? GetProvidedRestSecret(HttpContext context)
    {
        var authorization = context.Request.Headers.Authorization.ToString();
        if (authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return authorization["Bearer ".Length..].Trim();
        }

        return context.Request.Headers["X-CLOOPS-REST-SECRET"].FirstOrDefault();
    }

    private static bool FixedTimeEquals(string providedSecret, byte[] expectedSecretBytes)
    {
        var providedBytes = Encoding.UTF8.GetBytes(providedSecret);
        return providedBytes.Length == expectedSecretBytes.Length &&
               CryptographicOperations.FixedTimeEquals(providedBytes, expectedSecretBytes);
    }
}
