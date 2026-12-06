using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using InventoryOrderTracker.Api.Data;
using InventoryOrderTracker.Api.Models;
using InventoryOrderTracker.Api.Storage;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace InventoryOrderTracker.Tests;

/// <summary>
/// Boots the real API in memory against its own SQL Server database. Startup runs the
/// EF Core migrations and seed data exactly as local development does.
/// </summary>
public class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly string _databaseName = $"OrderTrackerTest_{Guid.NewGuid():N}";
    private string _connectionString = string.Empty;

    /// <summary>What the API has written to file storage during this test class.</summary>
    public InMemoryFileStore Files { get; } = new();

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    public async Task InitializeAsync()
    {
        _connectionString = await TestSqlServer.CreateDatabaseAsync(_databaseName);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:DefaultConnection", _connectionString);

        // The tests send far more than a visitor would; RateLimitingTests covers the limit.
        builder.UseSetting("RateLimiting:PermitLimit", "1000000");

        // Satisfies startup; the store itself is replaced with an in-memory one below.
        builder.UseSetting("Storage:ConnectionString", "UseDevelopmentStorage=true");

        // Real Entra token validation, pointed at a test tenant whose signing key we hold.
        builder.UseSetting("Auth:Mode", "Entra");
        builder.UseSetting("Entra:TenantId", TestTokens.TenantId);
        builder.UseSetting("Entra:ClientId", TestTokens.ClientId);
        builder.ConfigureServices(services =>
        {
            services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
            {
                var metadata = new OpenIdConnectConfiguration { Issuer = TestTokens.Issuer };
                metadata.SigningKeys.Add(TestTokens.SigningKey);
                options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(metadata);
            });

            services.RemoveAll<IFileStore>();
            services.AddSingleton<IFileStore>(Files);
        });
    }

    /// <summary>
    /// CreateClient() returns a client signed in as a Manager, which is what the tests of
    /// business rules need. Use the methods below to act as someone else.
    /// </summary>
    protected override void ConfigureClient(HttpClient client)
    {
        base.ConfigureClient(client);
        client.DefaultRequestHeaders.Authorization = Bearer(TestTokens.Create("Manager", "Test Manager"));
    }

    public HttpClient CreateClientAs(string? role, string name = "Test User") =>
        CreateClientWithToken(TestTokens.Create(role, name));

    public HttpClient CreateClientWithToken(string token)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = Bearer(token);
        return client;
    }

    public HttpClient CreateAnonymousClient()
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = null;
        return client;
    }

    private static AuthenticationHeaderValue Bearer(string token) => new("Bearer", token);

    async Task IAsyncLifetime.DisposeAsync()
    {
        // Drop the per-class database so repeated runs don't pile up on a shared server.
        if (_connectionString.Length > 0)
        {
            var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlServer(_connectionString).Options;
            await using var db = new AppDbContext(options);
            await db.Database.EnsureDeletedAsync();
        }
        await base.DisposeAsync();
    }
}

public record ErrorBody(string Message, string Code);

public static class ApiClientExtensions
{
    /// <summary>
    /// Creates a product with a unique SKU so tests sharing a database never collide.
    /// </summary>
    public static async Task<Product> CreateProductAsync(this HttpClient client, int quantityOnHand, int reorderThreshold = 0)
    {
        var sku = $"TST-{Guid.NewGuid():N}"[..20];
        var response = await client.PostAsJsonAsync("/api/products", new
        {
            name = $"Test Product {sku}",
            sku,
            quantityOnHand,
            reorderThreshold
        });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<Product>(ApiFactory.Json))!;
    }

    public static async Task<Product> GetProductAsync(this HttpClient client, int id) =>
        (await client.GetFromJsonAsync<Product>($"/api/products/{id}", ApiFactory.Json))!;

    public static Task<HttpResponseMessage> CreateOrderAsync(this HttpClient client, params (int ProductId, int Quantity)[] items) =>
        client.PostAsJsonAsync("/api/orders", new
        {
            customerName = "Acme Pharmacy",
            items = items.Select(i => new { productId = i.ProductId, quantity = i.Quantity })
        });

    public static Task<HttpResponseMessage> AdvanceStatusAsync(this HttpClient client, int orderId, string? note = null) =>
        client.PutAsJsonAsync($"/api/orders/{orderId}/status", new { note });

    /// <summary>Posts one file as multipart form data, the way a browser file input does.</summary>
    public static Task<HttpResponseMessage> UploadAsync(this HttpClient client, string url, string fileName, byte[] content, string contentType = "application/octet-stream")
    {
        var file = new ByteArrayContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        return client.PostAsync(url, new MultipartFormDataContent { { file, "file", fileName } });
    }

    public static Task<HttpResponseMessage> ImportProductsAsync(this HttpClient client, string csv, string fileName = "products.csv") =>
        client.UploadAsync("/api/imports/products", fileName, System.Text.Encoding.UTF8.GetBytes(csv), "text/csv");

    public static async Task<Product> GetProductBySkuAsync(this HttpClient client, string sku) =>
        (await client.GetFromJsonAsync<List<Product>>("/api/products", ApiFactory.Json))!.Single(p => p.Sku == sku);

    public static async Task<T> ReadAsync<T>(this HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<T>(ApiFactory.Json))!;
}
