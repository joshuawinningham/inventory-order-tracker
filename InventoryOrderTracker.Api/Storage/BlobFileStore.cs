using System.Collections.Concurrent;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;

namespace InventoryOrderTracker.Api.Storage;

public class BlobFileStore : IFileStore
{
    private readonly BlobServiceClient _service;
    private readonly ConcurrentDictionary<string, Task> _ensuredContainers = new();

    public BlobFileStore(BlobServiceClient service)
    {
        _service = service;
    }

    public async Task SaveAsync(string container, string name, Stream content, string contentType, CancellationToken ct = default)
    {
        var blob = (await ContainerAsync(container)).GetBlobClient(name);
        await blob.UploadAsync(content, new BlobUploadOptions
        {
            HttpHeaders = new BlobHttpHeaders { ContentType = contentType },
        }, ct);
    }

    public async Task<Stream?> OpenReadAsync(string container, string name, CancellationToken ct = default)
    {
        var blob = (await ContainerAsync(container)).GetBlobClient(name);
        try
        {
            return await blob.OpenReadAsync(cancellationToken: ct);
        }
        catch (RequestFailedException e) when (e.Status == 404)
        {
            return null;
        }
    }

    public async Task<bool> DeleteAsync(string container, string name, CancellationToken ct = default)
    {
        var blob = (await ContainerAsync(container)).GetBlobClient(name);
        return await blob.DeleteIfExistsAsync(cancellationToken: ct);
    }

    public async Task<IReadOnlyList<StoredFile>> ListAsync(string container, string prefix, CancellationToken ct = default)
    {
        var files = new List<StoredFile>();
        await foreach (var blob in (await ContainerAsync(container)).GetBlobsAsync(BlobTraits.None, BlobStates.None, prefix, ct))
        {
            files.Add(new StoredFile(
                blob.Name,
                blob.Properties.ContentLength ?? 0,
                blob.Properties.CreatedOn ?? DateTimeOffset.MinValue));
        }
        return files;
    }

    // Containers are private (no anonymous access) and created on first use. The first
    // call per container is remembered so later calls skip the round trip; a failed
    // attempt is forgotten so the next call tries again.
    private async Task<BlobContainerClient> ContainerAsync(string name)
    {
        var client = _service.GetBlobContainerClient(name);
        try
        {
            await _ensuredContainers.GetOrAdd(name, _ => client.CreateIfNotExistsAsync(PublicAccessType.None));
        }
        catch
        {
            _ensuredContainers.TryRemove(name, out _);
            throw;
        }
        return client;
    }
}
