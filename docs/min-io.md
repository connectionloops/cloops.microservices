# MinIO

Inject `IObjectStore` to store files and other blobs in MinIO. Objects are streamed, never held in memory as a whole.

## Configuration

| Variable                | Description                                                                                  | Default          |
| ----------------------- | -------------------------------------------------------------------------------------------- | ---------------- |
| `MINIO_ENDPOINT`        | `host:port` or a URL. **Object storage is off when this is empty**                           | None             |
| `MINIO_ACCESS_KEY`      | Access key. Without it a warning is logged and object storage stays off                      | None             |
| `MINIO_SECRET_KEY`      | Secret key. Without it a warning is logged and object storage stays off                      | None             |
| `MINIO_USE_SSL`         | Use TLS for an endpoint given without a scheme. An explicit `http://` or `https://` wins     | `True`           |
| `MINIO_REGION`          | Region requests are signed for. Set it only when the server has a custom one                 | `us-east-1`      |
| `MINIO_PUBLIC_ENDPOINT` | Endpoint written into presigned URLs, when browsers cannot reach `MINIO_ENDPOINT`            | `MINIO_ENDPOINT` |

```bash
export MINIO_ENDPOINT=http://minio.minio.svc:9000        # what the pod uses
export MINIO_PUBLIC_ENDPOINT=https://minio.example.com   # what browsers use
```

## Usage

```csharp
using CLOOPS.microservices;

namespace yourapp.services;

public class ReportService(IObjectStore store)
{
    private const string Bucket = "reports";

    public async Task SaveAsync(string id, Stream pdf, CancellationToken ct)
    {
        await store.EnsureBucketAsync(Bucket, ct); // once at startup is enough
        await store.PutAsync(Bucket, $"2026/{id}.pdf", pdf, "application/pdf", ct);
    }

    public async Task<bool> CopyToAsync(string id, Stream destination, CancellationToken ct)
    {
        await using var pdf = await store.GetAsync(Bucket, $"2026/{id}.pdf", ct);
        if (pdf is null) return false; // no such object

        await pdf.CopyToAsync(destination, ct);
        return true;
    }

    public async Task<long> TotalSizeAsync(CancellationToken ct)
    {
        long total = 0;
        await foreach (var report in store.ListAsync(Bucket, "2026/", ct)) total += report.Size;
        return total;
    }
}
```

- **Always dispose the stream from `GetAsync`.** It holds a connection until you do.
- `GetAsync` and `StatAsync` return `null` for a missing object. Error responses throw `AmazonS3Exception`.
- For a missing **bucket**, `GetAsync` throws but `StatAsync` returns `null`: MinIO does not tell it which of the two is missing.
- A request that is not answered in full throws `AmazonClientException` after 20 seconds, plus the time its body needs at 64 KiB/s. Reading a download has no time limit, so pass a `CancellationToken`.
- `PutAsync` reads from the stream's current position and leaves it open. The length need not be known, so a request body can be passed straight in.
- An upload of unknown length can be at most about 48 GiB (10,000 parts of 5 MiB). A seekable stream has no such limit below MinIO's own.
- `DeleteAsync` succeeds when the object is already gone.

## Presigned URLs

Let browsers transfer files directly to and from MinIO instead of through your service:

```csharp
Uri upload = await store.PresignPutAsync("reports", key, TimeSpan.FromMinutes(5), "application/pdf", ct);
Uri download = await store.PresignGetAsync("reports", key, TimeSpan.FromMinutes(5), ct);
```

The upload must send the same `Content-Type` it was signed with, or MinIO answers 403. A presigned upload does **not** limit the size: check it with `StatAsync` afterwards. The validity must be between 1 second and 7 days.

## Running locally

```bash
docker run -d --name minio -p 127.0.0.1:9000:9000 --tmpfs /data \
  -e MINIO_ROOT_USER=dev -e MINIO_ROOT_PASSWORD=dev-secret \
  cleanstart/minio:latest server /data

export MINIO_ENDPOINT=http://127.0.0.1:9000 MINIO_ACCESS_KEY=dev MINIO_SECRET_KEY=dev-secret
```

MinIO itself no longer publishes images, so this uses one from CleanStart. With `--tmpfs`, the files are gone when the container stops.

---

[Back to documentation index](./README.md)
