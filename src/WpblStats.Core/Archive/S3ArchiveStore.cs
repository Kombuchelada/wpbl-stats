using Amazon.S3;
using Amazon.S3.Model;

namespace WpblStats.Core.Archive;

/// <summary>
/// An <see cref="IArchiveStore"/> over an S3-compatible bucket — in production the
/// DigitalOcean Spaces bucket that is the canonical Archive. Reading and writing are
/// separate seams (<see cref="IArchiveWriter"/>) precisely so a read-only credential can
/// be handed out as a store that cannot write: what an instance may actually do is
/// decided by the key it was built with, not by this class.
/// </summary>
public sealed class S3ArchiveStore(IAmazonS3 client, string bucket) : IArchiveStore, IArchiveWriter
{
    public async Task<IReadOnlyList<string>> ListAsync(string prefix, CancellationToken cancellationToken = default)
    {
        var keys = new List<string>();
        var request = new ListObjectsV2Request { BucketName = bucket, Prefix = prefix };
        ListObjectsV2Response response;
        do
        {
            response = await client.ListObjectsV2Async(request, cancellationToken);
            keys.AddRange(response.S3Objects?.Select(o => o.Key) ?? []);
            // One page holds 1000 keys; a season of snapshots is far more than that.
            request.ContinuationToken = response.NextContinuationToken;
        }
        while (response.IsTruncated ?? false);

        // S3 already returns keys in UTF-8 binary order, which is the contract's ordinal
        // order; sorting keeps that a property of this store rather than of the provider.
        keys.Sort(StringComparer.Ordinal);
        return keys;
    }

    public async Task WriteAsync(string key, ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default)
    {
        // MemoryStream over the caller's bytes: capture syncs whole capture files, which
        // run to tens of megabytes, and re-encoding them anywhere on the way would be
        // both wasteful and a chance to stop being byte-faithful.
        using var body = new MemoryStream(content.ToArray(), writable: false);
        await client.PutObjectAsync(new PutObjectRequest
        {
            BucketName = bucket,
            Key = key,
            InputStream = body,
            // The SDK's default is to checksum with CRC32 and hand the server a trailing
            // checksum, which Spaces accepts; naming it keeps a corrupted upload a failed
            // upload rather than a silently truncated object.
            ChecksumAlgorithm = ChecksumAlgorithm.CRC32,
        }, cancellationToken);
    }

    public async Task<string> ReadAsync(string key, CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await client.GetObjectAsync(bucket, key, cancellationToken);
            using var reader = new StreamReader(response.ResponseStream);
            return await reader.ReadToEndAsync(cancellationToken);
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            // The contract speaks in keys and one missing-object failure, whichever store
            // is underneath — see FilesystemArchiveStore. Only 404 maps: a credential
            // that cannot list gets 403 here instead, and that is a broken deployment
            // rather than a missing snapshot, so it should surface as itself.
            throw new FileNotFoundException($"No archive object with key '{key}'", key, ex);
        }
    }
}
