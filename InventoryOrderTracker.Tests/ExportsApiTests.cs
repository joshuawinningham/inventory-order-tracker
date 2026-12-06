using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using InventoryOrderTracker.Api.Models;
using InventoryOrderTracker.Api.Storage;

namespace InventoryOrderTracker.Tests;

public class ExportsApiTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;
    private readonly HttpClient _client;

    public ExportsApiTests(ApiFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    private async Task<(string FileName, string[] Lines)> ExportAsync(string query = "")
    {
        var response = await _client.PostAsync($"/api/exports/orders{query}", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/csv", response.Content.Headers.ContentType!.MediaType);

        var text = (await response.Content.ReadAsStringAsync()).TrimStart('﻿');
        var fileName = response.Content.Headers.ContentDisposition!.FileNameStar ?? response.Content.Headers.ContentDisposition.FileName!;
        return (fileName, text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries));
    }

    private async Task<Order> CreateOrderAsync(string customerName, params (int ProductId, int Quantity)[] items)
    {
        var response = await _client.PostAsJsonAsync("/api/orders", new
        {
            customerName,
            items = items.Select(i => new { productId = i.ProductId, quantity = i.Quantity })
        });
        return await response.ReadAsync<Order>();
    }

    [Fact]
    public async Task Export_WritesAHeaderAndOneRowPerOrderLine()
    {
        var first = await _client.CreateProductAsync(quantityOnHand: 50);
        var second = await _client.CreateProductAsync(quantityOnHand: 50);
        var order = await CreateOrderAsync("Two Line Pharmacy", (first.Id, 3), (second.Id, 4));

        var (_, lines) = await ExportAsync();

        Assert.Equal("OrderId,CustomerName,Status,CreatedAtUtc,UpdatedAtUtc,Sku,ProductName,Quantity", lines[0]);
        var rows = lines.Where(l => l.StartsWith($"{order.Id},")).ToList();
        Assert.Equal(2, rows.Count);
        Assert.Contains(rows, r => r.Contains($",{first.Sku},") && r.EndsWith(",3"));
        Assert.Contains(rows, r => r.Contains($",{second.Sku},") && r.EndsWith(",4"));
        Assert.All(rows, r => Assert.Contains(",Two Line Pharmacy,Pending,", r));
    }

    [Fact]
    public async Task Export_WritesTimestampsAsUtc()
    {
        var product = await _client.CreateProductAsync(quantityOnHand: 5);
        var order = await CreateOrderAsync("Utc Clinic", (product.Id, 1));

        var (_, lines) = await ExportAsync();

        var created = lines.Single(l => l.StartsWith($"{order.Id},")).Split(',')[3];
        Assert.EndsWith("Z", created);
        Assert.Equal(order.CreatedAt, DateTime.Parse(created).ToUniversalTime(), TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task Export_FiltersByStatus()
    {
        var product = await _client.CreateProductAsync(quantityOnHand: 5);
        var pending = await CreateOrderAsync("Pending Co", (product.Id, 1));
        var processing = await CreateOrderAsync("Processing Co", (product.Id, 1));
        await _client.AdvanceStatusAsync(processing.Id);

        var (_, lines) = await ExportAsync("?status=Processing");

        Assert.Contains(lines, l => l.StartsWith($"{processing.Id},"));
        Assert.DoesNotContain(lines, l => l.StartsWith($"{pending.Id},"));
        Assert.All(lines.Skip(1), l => Assert.Contains(",Processing,", l));
    }

    [Fact]
    public async Task Export_FiltersByCreatedDateRange()
    {
        // Demo orders are seeded from six days ago up to an hour ago
        var all = (await ExportAsync()).Lines.Length;
        var lastTwoDays = (await ExportAsync($"?from={DateTime.UtcNow.AddDays(-2):O}")).Lines;
        var future = (await ExportAsync($"?from={DateTime.UtcNow.AddDays(1):O}")).Lines;

        Assert.True(lastTwoDays.Length < all);
        Assert.DoesNotContain(lastTwoDays, l => l.Contains("Riverside Family Pharmacy"));   // six days old
        Assert.Contains(lastTwoDays, l => l.Contains("Westgate Pharmacy"));                 // an hour old
        Assert.Single(future);   // header only
    }

    [Fact]
    public async Task Export_RejectsAPeriodThatEndsBeforeItStarts()
    {
        var response = await _client.PostAsync("/api/exports/orders?from=2026-06-02&to=2026-06-01", null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("INVALID_PERIOD", (await response.ReadAsync<ErrorBody>()).Code);
    }

    [Fact]
    public async Task Export_QuotesCommasAndDefusesSpreadsheetFormulas()
    {
        var product = await _client.CreateProductAsync(quantityOnHand: 5);
        var comma = await CreateOrderAsync("Smith, Jones & Co", (product.Id, 1));
        var formula = await CreateOrderAsync("=HYPERLINK(\"http://evil.example\",\"Click\")", (product.Id, 1));

        var (_, lines) = await ExportAsync();

        Assert.StartsWith($"{comma.Id},\"Smith, Jones & Co\",", lines.Single(l => l.StartsWith($"{comma.Id},")));
        // Leading apostrophe makes a spreadsheet show the text instead of running it
        Assert.StartsWith($"{formula.Id},\"'=HYPERLINK(", lines.Single(l => l.StartsWith($"{formula.Id},")));
    }

    [Fact]
    public async Task Export_KeepsACopyInStorageThatCanBeListedAndDownloadedAgain()
    {
        var response = await _client.PostAsync("/api/exports/orders", null);
        var bytes = await response.Content.ReadAsByteArrayAsync();
        var fileName = response.Content.Headers.ContentDisposition!.FileNameStar!;

        var stored = _factory.Files.NamesIn(FileContainers.Exports).Single(n => n.EndsWith(fileName));
        Assert.Equal(bytes, _factory.Files.Read(FileContainers.Exports, stored));

        var recent = JsonDocument.Parse(await _client.GetStringAsync("/api/exports")).RootElement;
        var listed = recent.EnumerateArray().Single(e => e.GetProperty("name").GetString()!.EndsWith(fileName));
        Assert.Equal(bytes.Length, listed.GetProperty("sizeBytes").GetInt64());

        var again = await _client.GetAsync($"/api/exports/{listed.GetProperty("name").GetString()}");
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(bytes, await again.Content.ReadAsByteArrayAsync());
    }

    [Theory]
    [InlineData("/api/exports/2026/12/notes.csv")]
    [InlineData("/api/exports/2026/12/orders-20261206-101500-zzzzzzzz.csv")]
    [InlineData("/api/exports/..%2F..%2Fimports/12/orders-20261206-101500-0123abcd.csv")]
    public async Task ExportDownload_OnlyServesNamesTheExporterGenerates(string url)
    {
        var response = await _client.GetAsync(url);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Exports_AreForSignedInViewersAndManagers()
    {
        var guest = _factory.CreateAnonymousClient();
        var viewer = _factory.CreateClientAs("Viewer");
        var noRole = _factory.CreateClientAs(role: null);

        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.PostAsync("/api/exports/orders", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.GetAsync("/api/exports")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await noRole.PostAsync("/api/exports/orders", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await viewer.PostAsync("/api/exports/orders", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync("/api/exports")).StatusCode);
    }
}
