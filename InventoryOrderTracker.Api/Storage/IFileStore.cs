namespace InventoryOrderTracker.Api.Storage;

public record StoredFile(string Name, long SizeBytes, DateTimeOffset CreatedAt);

/// <summary>
/// File storage as the rest of the API sees it. In Azure and in local development this is
/// Blob Storage (<see cref="BlobFileStore"/>); the API tests swap in an in-memory store.
/// </summary>
public interface IFileStore
{
    Task SaveAsync(string container, string name, Stream content, string contentType, CancellationToken ct = default);

    /// <summary>Returns null when the file does not exist.</summary>
    Task<Stream?> OpenReadAsync(string container, string name, CancellationToken ct = default);

    Task<bool> DeleteAsync(string container, string name, CancellationToken ct = default);

    Task<IReadOnlyList<StoredFile>> ListAsync(string container, string prefix, CancellationToken ct = default);
}

public static class FileContainers
{
    /// <summary>Uploaded product CSV files and their rejected-row reports.</summary>
    public const string Imports = "imports";

    /// <summary>Generated order exports.</summary>
    public const string Exports = "exports";

    /// <summary>Files attached to orders, such as packing slips.</summary>
    public const string Attachments = "attachments";
}
