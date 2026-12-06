using Azure.Identity;
using Azure.Storage.Blobs;

namespace InventoryOrderTracker.Api.Storage;

public static class StorageExtensions
{
    /// <summary>
    /// Storage:BlobServiceUri (Azure) signs in with the app's managed identity, so there is
    /// no account key anywhere. Storage:ConnectionString is for the local Azurite emulator.
    /// </summary>
    public static void AddOrderTrackerStorage(this WebApplicationBuilder builder)
    {
        var serviceUri = builder.Configuration["Storage:BlobServiceUri"];
        var connectionString = builder.Configuration["Storage:ConnectionString"];

        BlobServiceClient client;
        if (!string.IsNullOrWhiteSpace(serviceUri))
            client = new BlobServiceClient(new Uri(serviceUri), new DefaultAzureCredential());
        else if (!string.IsNullOrWhiteSpace(connectionString))
            client = new BlobServiceClient(connectionString);
        else
            throw new InvalidOperationException("Set Storage:BlobServiceUri (Azure) or Storage:ConnectionString (Azurite).");

        builder.Services.AddSingleton(client);
        builder.Services.AddSingleton<IFileStore, BlobFileStore>();
    }
}
