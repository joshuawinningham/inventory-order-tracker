using System.Net.Sockets;
using System.Text;
using Azure.Storage.Blobs;
using InventoryOrderTracker.Api.Storage;
using Testcontainers.Azurite;

namespace InventoryOrderTracker.Tests;

/// <summary>
/// Runs the real Blob Storage code against Azurite, Microsoft's storage emulator:
/// the one named by ORDERTRACKER_TEST_BLOB (CI), the local development container if it is
/// running, or a throwaway container. Never Azure.
/// </summary>
public class AzuriteFixture : IAsyncLifetime
{
    private AzuriteContainer? _container;

    public BlobServiceClient Service { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        var connectionString = Environment.GetEnvironmentVariable("ORDERTRACKER_TEST_BLOB");
        if (string.IsNullOrWhiteSpace(connectionString) && await IsListeningAsync("127.0.0.1", 10000))
            connectionString = "UseDevelopmentStorage=true";

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            _container = new AzuriteBuilder()
                .WithImage("mcr.microsoft.com/azure-storage/azurite:latest")
                .WithCommand("--skipApiVersionCheck")
                .Build();
            await _container.StartAsync();
            connectionString = _container.GetConnectionString();
        }

        Service = new BlobServiceClient(connectionString);
    }

    public async Task DisposeAsync()
    {
        if (_container is not null)
            await _container.DisposeAsync();
    }

    private static async Task<bool> IsListeningAsync(string host, int port)
    {
        try
        {
            using var client = new TcpClient();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            await client.ConnectAsync(host, port, timeout.Token);
            return true;
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException)
        {
            return false;
        }
    }
}

public class BlobFileStoreTests : IClassFixture<AzuriteFixture>, IAsyncLifetime
{
    private readonly BlobServiceClient _service;
    private readonly BlobFileStore _store;
    // A container of its own per test, so runs never see each other's files
    private readonly string _container = $"test-{Guid.NewGuid():N}";

    public BlobFileStoreTests(AzuriteFixture azurite)
    {
        _service = azurite.Service;
        _store = new BlobFileStore(_service);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync() => _service.GetBlobContainerClient(_container).DeleteIfExistsAsync();

    private static MemoryStream Bytes(string text) => new(Encoding.UTF8.GetBytes(text));

    private static async Task<string> TextAsync(Stream stream)
    {
        await using (stream)
        using (var reader = new StreamReader(stream))
            return await reader.ReadToEndAsync();
    }

    [Fact]
    public async Task Save_CreatesAPrivateContainerAndStoresContentWithItsType()
    {
        await _store.SaveAsync(_container, "2026/12/abc/original.csv", Bytes("Sku,QuantityOnHand\nA,1\n"), "text/csv");

        var container = _service.GetBlobContainerClient(_container);
        var properties = await container.GetBlobClient("2026/12/abc/original.csv").GetPropertiesAsync();
        Assert.Equal("text/csv", properties.Value.ContentType);
        Assert.Equal(Azure.Storage.Blobs.Models.PublicAccessType.None, (await container.GetAccessPolicyAsync()).Value.BlobPublicAccess);
    }

    [Fact]
    public async Task OpenRead_ReturnsWhatWasSaved_AndNullWhenThereIsNoSuchFile()
    {
        await _store.SaveAsync(_container, "report.csv", Bytes("hello blob"), "text/csv");

        Assert.Equal("hello blob", await TextAsync((await _store.OpenReadAsync(_container, "report.csv"))!));
        Assert.Null(await _store.OpenReadAsync(_container, "missing.csv"));
    }

    [Fact]
    public async Task List_ReturnsOnlyFilesUnderThePrefixWithTheirSizes()
    {
        await _store.SaveAsync(_container, "orders/2026/12/a.csv", Bytes("12345"), "text/csv");
        await _store.SaveAsync(_container, "orders/2026/12/b.csv", Bytes("1234567890"), "text/csv");
        await _store.SaveAsync(_container, "other/c.csv", Bytes("x"), "text/csv");

        var files = await _store.ListAsync(_container, "orders/");

        Assert.Equal(new[] { ("orders/2026/12/a.csv", 5L), ("orders/2026/12/b.csv", 10L) },
            files.OrderBy(f => f.Name).Select(f => (f.Name, f.SizeBytes)));
        Assert.All(files, f => Assert.True(f.CreatedAt > DateTimeOffset.UtcNow.AddMinutes(-5)));
    }

    [Fact]
    public async Task Delete_RemovesTheFile_AndSaysWhetherThereWasOne()
    {
        await _store.SaveAsync(_container, "slip.pdf", Bytes("%PDF-"), "application/pdf");

        Assert.True(await _store.DeleteAsync(_container, "slip.pdf"));
        Assert.False(await _store.DeleteAsync(_container, "slip.pdf"));
        Assert.Null(await _store.OpenReadAsync(_container, "slip.pdf"));
    }
}
