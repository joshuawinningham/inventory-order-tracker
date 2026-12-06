using System.Collections.Concurrent;
using InventoryOrderTracker.Api.Storage;

namespace InventoryOrderTracker.Tests;

/// <summary>
/// Stands in for Blob Storage in the API tests and lets them look at what was stored.
/// The real <see cref="BlobFileStore"/> is tested separately against the Azurite emulator.
/// </summary>
public class InMemoryFileStore : IFileStore
{
    private readonly ConcurrentDictionary<(string Container, string Name), (byte[] Content, string ContentType, DateTimeOffset CreatedAt)> _files = new();

    public IEnumerable<string> NamesIn(string container) =>
        _files.Keys.Where(k => k.Container == container).Select(k => k.Name).OrderBy(n => n);

    public byte[] Read(string container, string name) => _files[(container, name)].Content;

    public string ReadText(string container, string name) =>
        new StreamReader(new MemoryStream(Read(container, name))).ReadToEnd();

    public async Task SaveAsync(string container, string name, Stream content, string contentType, CancellationToken ct = default)
    {
        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, ct);
        _files[(container, name)] = (buffer.ToArray(), contentType, DateTimeOffset.UtcNow);
    }

    public Task<Stream?> OpenReadAsync(string container, string name, CancellationToken ct = default) =>
        Task.FromResult<Stream?>(_files.TryGetValue((container, name), out var file) ? new MemoryStream(file.Content) : null);

    public Task<bool> DeleteAsync(string container, string name, CancellationToken ct = default) =>
        Task.FromResult(_files.TryRemove((container, name), out _));

    public Task<IReadOnlyList<StoredFile>> ListAsync(string container, string prefix, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<StoredFile>>(_files
            .Where(f => f.Key.Container == container && f.Key.Name.StartsWith(prefix))
            .Select(f => new StoredFile(f.Key.Name, f.Value.Content.Length, f.Value.CreatedAt))
            .ToList());
}
