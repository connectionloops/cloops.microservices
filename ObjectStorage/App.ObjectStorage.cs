using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace CLOOPS.microservices;

public partial class App
{
    private void ConfigureObjectStorage()
    {
        if (string.IsNullOrWhiteSpace(appSettings.ObjectStoreEndpoint)) return;

        var missing = string.Join(", ", new[]
            {
                (Name: "MINIO_ACCESS_KEY", Value: appSettings.ObjectStoreAccessKey),
                (Name: "MINIO_SECRET_KEY", Value: appSettings.ObjectStoreSecretKey),
            }
            .Where(key => string.IsNullOrWhiteSpace(key.Value))
            .Select(key => key.Name));
        if (missing.Length > 0)
        {
            Log.Warning("⚠️ Object storage is off: MINIO_ENDPOINT is set but {Missing} is missing", missing);
            return;
        }

        builder.Services.AddSingleton<IObjectStore>(new S3ObjectStore(appSettings));
        Log.Information("✅ Configured object storage");
    }
}
