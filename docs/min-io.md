# MinIO

Part of [Data Persistence](./data-persistence.md).

Inject `IObjectStore` to store files and other blobs in MinIO. Objects are streamed, never held in memory as a whole.

## Turn it on

```bash
export MINIO_ENDPOINT=http://minio.minio.svc:9000        # what the pod uses
export MINIO_ACCESS_KEY=... MINIO_SECRET_KEY=...
export MINIO_PUBLIC_ENDPOINT=https://minio.example.com   # what browsers use, only for presigned URLs
```

All three of the first are needed. If the endpoint is set but a key is missing, the app logs `⚠️ Object storage is off` and does not register `IObjectStore`.

An endpoint without a scheme, such as `minio:9000`, uses TLS. Write `http://` or set `MINIO_USE_SSL=False` for a server without it. For a custom region, set `MINIO_REGION`. See [config](./config.md#storage-and-search).

## Example

```csharp
using CLOOPS.microservices;

namespace YourApp.Services;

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

## Methods

| Method | What it does |
| --- | --- |
| `EnsureBucketAsync` | Creates the bucket unless it exists. Safe on every replica |
| `PutAsync` | Stores a stream, replacing any object with that key |
| `GetAsync` | Opens an object for reading, or returns `null` |
| `StatAsync` | Returns an `ObjectInfo` without the content, or `null` |
| `DeleteAsync` | Deletes one object. Succeeds when it is already gone |
| `ListAsync` | Streams an `ObjectInfo` for every key that starts with the prefix, in key order. All pages are fetched for you |
| `PresignGetAsync`, `PresignPutAsync` | Sign a URL for a browser, see [below](#presigned-urls) |

**Buckets must exist.** Nothing creates one for you: call `EnsureBucketAsync`, or create it when you set up the server. If the bucket exists, `EnsureBucketAsync` needs no right to create one.

`ObjectInfo` has:

| Property | |
| --- | --- |
| `Key`, `Size` | The size is in bytes |
| `LastModified` | In UTC |
| `ETag` | Changes with the content. It has no quotes, and is not always an MD5 |
| `ContentType` | From `StatAsync` only; `null` in listings |

There are no folders. `2026/` is only the start of a key.

## Uploading

- `PutAsync` reads from the stream's current position and leaves it open. The length need not be known, so a request body can be passed straight in.
- The content type is `application/octet-stream` unless you pass one.
- The object appears when the upload is complete. After a cancelled upload the old object, if any, is still there.
- An upload of unknown length can be at most about 48 GiB (10,000 parts of 5 MiB). A seekable stream has no such limit below MinIO's own.

## Downloading

- **Always dispose the stream from `GetAsync`.** It holds a connection until you do. You need not read it to the end.
- The stream cannot seek. Copy it to a file or a `MemoryStream` for a library that needs that.

## Presigned URLs

Let browsers transfer files directly to and from MinIO, instead of through your service:

```csharp
Uri upload = await store.PresignPutAsync("uploads", key, TimeSpan.FromMinutes(5), "application/pdf", ct);
Uri download = await store.PresignGetAsync("uploads", key, TimeSpan.FromMinutes(5), ct);
```

```js
await fetch(upload, { method: "PUT", headers: { "Content-Type": "application/pdf" }, body: file });
```

- The upload must send the same `Content-Type` it was signed with, or MinIO answers 403.
- It does **not** limit the size. Check it with `StatAsync` afterwards.
- The validity must be between 1 second and 7 days. A URL cannot be withdrawn, and anyone who has it can use it, so keep it short.
- Signing makes no network call. It does not check that the object or the bucket exists.
- URLs use `MINIO_PUBLIC_ENDPOINT`. The host is part of the signature, so do not replace it afterwards.

## Missing objects and errors

| | Missing object | Missing bucket |
| --- | --- | --- |
| `GetAsync` | `null` | Throws |
| `StatAsync` | `null` | `null`: MinIO does not say which of the two is missing |
| `DeleteAsync` | Succeeds | Throws |
| `PutAsync`, `ListAsync` | | Throws |

Error answers throw `AmazonS3Exception`, with the reason in `ErrorCode`:

```csharp
using Amazon.S3;
using CLOOPS.microservices;
using Microsoft.Extensions.Logging;

namespace YourApp.Services;

public class UploadService(IObjectStore store, ILogger<UploadService> logger)
{
    public async Task SaveAsync(string key, Stream content, CancellationToken ct)
    {
        try
        {
            await store.PutAsync("uploads", key, content, ct: ct);
        }
        catch (AmazonS3Exception ex) when (ex.ErrorCode == "NoSuchBucket")
        {
            logger.LogError("Create the bucket 'uploads' first");
            throw;
        }
    }
}
```

**Timeouts:** a request that is not answered in full within 20 seconds throws `AmazonClientException`. An upload gets extra time for its size, at 64 KiB/s. Reading a download has no time limit, so pass a `CancellationToken`.

## Watching it

- `✅ Configured object storage` at startup means the settings were found. The SDK does not connect at that point.
- Calls appear as outgoing HTTP spans and metrics, see [Tracing](./tracing.md).
- `/readyz` does not check MinIO. [Add your own check](./rest.md#your-own-check) if the service is useless without it.

## Troubleshooting

| Symptom | Cause and fix |
| --- | --- |
| Cannot resolve `IObjectStore` | The endpoint or a key is missing. Look for the warning in the log |
| TLS or SSL error on connect | The server has no TLS. Write `http://` in `MINIO_ENDPOINT` |
| `SignatureDoesNotMatch` on every call | Wrong secret key |
| `AuthorizationHeaderMalformed` | The server has a custom region. Set `MINIO_REGION` |
| A presigned URL gives 403 | It expired, the `Content-Type` differs, or a proxy changed the host |
| The browser cannot reach a presigned URL | It contains the internal host. Set `MINIO_PUBLIC_ENDPOINT` |
| `BadRequest` from `EnsureBucketAsync` | Bucket names allow only lower case letters, digits, `-` and `.`, with 3 to 63 characters |
| Calls hang after some time | Streams from `GetAsync` are not disposed |

## Running locally

This server loses its data when it stops:

```bash
docker run -d --name minio -p 127.0.0.1:9000:9000 --tmpfs /data \
  -e MINIO_ROOT_USER=dev -e MINIO_ROOT_PASSWORD=dev-secret \
  cleanstart/minio:latest server /data

export MINIO_ENDPOINT=http://127.0.0.1:9000 MINIO_ACCESS_KEY=dev MINIO_SECRET_KEY=dev-secret
```

MinIO itself no longer publishes images, so this uses one from CleanStart. With `--tmpfs`, the files are gone when the container stops.

---

[Back to documentation index](./README.md)
