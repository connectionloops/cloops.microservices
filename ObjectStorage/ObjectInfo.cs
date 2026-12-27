namespace CLOOPS.microservices;

/// <summary>Metadata of a stored object.</summary>
/// <param name="Key">Object key within its bucket.</param>
/// <param name="Size">Size in bytes.</param>
/// <param name="LastModified">When the object was last written.</param>
/// <param name="ETag">Entity tag, without quotes. Not always an MD5 of the content.</param>
/// <param name="ContentType">Content type; null in listings, which do not carry it.</param>
public sealed record ObjectInfo(string Key, long Size, DateTimeOffset LastModified, string ETag, string? ContentType = null);
