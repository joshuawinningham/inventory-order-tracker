using System.Net;
using System.Net.Http.Json;
using InventoryOrderTracker.Api.Imports;
using InventoryOrderTracker.Api.Models;
using InventoryOrderTracker.Api.Storage;

namespace InventoryOrderTracker.Tests;

public class ImportsApiTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;
    private readonly HttpClient _client;

    public ImportsApiTests(ApiFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    private static string Sku() => $"IMP-{Guid.NewGuid():N}"[..16];

    private async Task<ImportResult> ImportAsync(string csv)
    {
        var response = await _client.ImportProductsAsync(csv);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.ReadAsync<ImportResult>();
    }

    // ----- Applying good rows -----

    [Fact]
    public async Task Import_InsertsNewProductsAndUpdatesExistingOnesBySku()
    {
        var existing = await _client.CreateProductAsync(quantityOnHand: 10, reorderThreshold: 2);
        var newSku = Sku();

        var result = await ImportAsync($"""
            Sku,Name,QuantityOnHand,ReorderThreshold
            {existing.Sku},Renamed Product,75,5
            {newSku},Brand New Product,40,8
            """);

        Assert.Equal((2, 1, 1, 0, 0), (result.TotalRows, result.Inserted, result.Updated, result.Unchanged, result.Rejected));

        var updated = await _client.GetProductAsync(existing.Id);
        Assert.Equal(("Renamed Product", 75, 5), (updated.Name, updated.QuantityOnHand, updated.ReorderThreshold));

        var inserted = await _client.GetProductBySkuAsync(newSku);
        Assert.Equal(("Brand New Product", 40, 8), (inserted.Name, inserted.QuantityOnHand, inserted.ReorderThreshold));
    }

    [Fact]
    public async Task Import_ReportsPreviousAndNewQuantityForEachRow()
    {
        var product = await _client.CreateProductAsync(quantityOnHand: 30);
        var newSku = Sku();

        var result = await ImportAsync($"""
            Sku,Name,QuantityOnHand
            {product.Sku},,18
            {newSku},New One,50
            """);

        Assert.Equal(new ImportedRow(2, product.Sku, "Updated", 30, 18), result.Applied[0]);
        Assert.Equal(new ImportedRow(3, newSku, "Inserted", null, 50), result.Applied[1]);
        Assert.Equal(-12 + 50, result.NetQuantityChange);
    }

    [Fact]
    public async Task Import_LeavesNameAndThresholdAloneWhenTheirCellsAreBlank()
    {
        var product = await _client.CreateProductAsync(quantityOnHand: 10, reorderThreshold: 4);

        await ImportAsync($"""
            Sku,Name,QuantityOnHand,ReorderThreshold
            {product.Sku},,99,
            """);

        var after = await _client.GetProductAsync(product.Id);
        Assert.Equal((product.Name, 99, 4), (after.Name, after.QuantityOnHand, after.ReorderThreshold));
    }

    [Fact]
    public async Task Import_CountsARowThatChangesNothingAsUnchanged()
    {
        var product = await _client.CreateProductAsync(quantityOnHand: 10, reorderThreshold: 4);

        var result = await ImportAsync($"""
            Sku,Name,QuantityOnHand,ReorderThreshold
            {product.Sku},{product.Name},10,4
            """);

        Assert.Equal((0, 1), (result.Updated, result.Unchanged));
        Assert.Equal(product.UpdatedAt, (await _client.GetProductAsync(product.Id)).UpdatedAt);
    }

    [Fact]
    public async Task Import_AcceptsReorderedAndDifferentlySpelledHeadersQuotedCellsAndThousandsSeparators()
    {
        var sku = Sku();

        var result = await ImportAsync($"""
            quantity on hand,reorder_threshold,NAME,sku,Notes
            "1,200", 30 ,"Gauze, sterile 4x4",  {sku}  ,ignored column
            """);

        Assert.Equal(1, result.Inserted);
        var product = await _client.GetProductBySkuAsync(sku);
        Assert.Equal(("Gauze, sterile 4x4", 1200, 30), (product.Name, product.QuantityOnHand, product.ReorderThreshold));
    }

    [Fact]
    public async Task Import_MatchesExistingSkusWithoutRegardToCase()
    {
        var product = await _client.CreateProductAsync(quantityOnHand: 1);

        var result = await ImportAsync($"""
            Sku,QuantityOnHand
            {product.Sku.ToLowerInvariant()},7
            """);

        Assert.Equal(1, result.Updated);
        Assert.Equal(7, (await _client.GetProductAsync(product.Id)).QuantityOnHand);
    }

    // ----- Rejecting bad rows without blocking good ones -----

    [Fact]
    public async Task Import_AppliesGoodRowsAndReportsEachBadRowWithItsRowNumberAndReason()
    {
        var good = Sku();
        var negative = Sku();
        var text = Sku();
        var unnamed = Sku();
        var tooBig = Sku();

        var result = await ImportAsync($"""
            Sku,Name,QuantityOnHand,ReorderThreshold
            {good},Good Product,10,1
            ,No Sku,5,1
            {negative},Negative,-5,1
            {text},Text Quantity,lots,1
            {unnamed},,5,1
            {good},Good Product Again,20,1
            {tooBig},Too Big,1000001,1
            {Sku()},Missing Quantity,,1
            {Sku()},Decimal,2.5,1
            {Sku()},Bad Threshold,5,-1
            """);

        Assert.Equal((10, 1, 9), (result.TotalRows, result.Inserted, result.Rejected));
        Assert.Equal(10, (await _client.GetProductBySkuAsync(good)).QuantityOnHand);

        var errors = result.Errors.ToDictionary(e => e.Row, e => string.Join(" ", e.Errors));
        Assert.Contains("Sku is required", errors[3]);
        Assert.Contains("QuantityOnHand must be a whole number of 0 or more", errors[4]);
        Assert.Contains("QuantityOnHand must be a whole number", errors[5]);
        Assert.Contains("Name is required for a Sku that does not exist yet", errors[6]);
        Assert.Contains("Duplicate Sku: already on row 2", errors[7]);
        Assert.Contains("QuantityOnHand must be 1,000,000 or less", errors[8]);
        Assert.Contains("QuantityOnHand is required", errors[9]);
        Assert.Contains("QuantityOnHand must be a whole number", errors[10]);
        Assert.Contains("ReorderThreshold must be a whole number of 0 or more", errors[11]);

        // None of the rejected SKUs were created
        var skus = (await _client.GetFromJsonAsync<List<Product>>("/api/products", ApiFactory.Json))!.Select(p => p.Sku).ToList();
        Assert.DoesNotContain(negative, skus);
        Assert.DoesNotContain(text, skus);
        Assert.DoesNotContain(unnamed, skus);
        Assert.DoesNotContain(tooBig, skus);
    }

    [Fact]
    public async Task Import_ReportsEveryProblemOnARowNotJustTheFirst()
    {
        var result = await ImportAsync("""
            Sku,Name,QuantityOnHand,ReorderThreshold
            ,,abc,-3
            """);

        Assert.Equal(3, result.Errors.Single().Errors.Count);
    }

    [Fact]
    public async Task Import_TotalsAlwaysReconcile()
    {
        var existing = await _client.CreateProductAsync(quantityOnHand: 10);

        var result = await ImportAsync($"""
            Sku,Name,QuantityOnHand
            {existing.Sku},{existing.Name},10
            {existing.Sku},Duplicate,11
            {Sku()},New,5
            {Sku()},Bad,x
            """);

        Assert.Equal(result.TotalRows, result.Inserted + result.Updated + result.Unchanged + result.Rejected);
        Assert.Equal(result.Applied.Count, result.Inserted + result.Updated + result.Unchanged);
        Assert.Equal(result.Errors.Count, result.Rejected);
    }

    // ----- What is kept in storage -----

    [Fact]
    public async Task Import_StoresTheOriginalFileByteForByte()
    {
        var csv = $"Sku,Name,QuantityOnHand\r\n{Sku()},Stored Product,5\r\n";

        var result = await ImportAsync(csv);

        var download = await _client.GetAsync($"/api/imports/{result.ImportId}/original");
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal(csv, await download.Content.ReadAsStringAsync());
        Assert.Contains(_factory.Files.NamesIn(FileContainers.Imports), n => n.EndsWith("/original.csv"));
    }

    [Fact]
    public async Task Import_StoresARejectedRowsFileWithRowNumbersReasonsAndTheOriginalLines()
    {
        var bad = Sku();

        var result = await ImportAsync($"""
            Sku,Name,QuantityOnHand
            {Sku()},Fine,5
            {bad},"Has, comma",minus one
            """);

        var rejected = await (await _client.GetAsync($"/api/imports/{result.ImportId}/rejected")).Content.ReadAsStringAsync();
        var lines = rejected.TrimStart('﻿').Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal("Row,Errors,Sku,Name,QuantityOnHand", lines[0]);
        Assert.Equal($"3,\"QuantityOnHand must be a whole number of 0 or more (got 'minus one').\",{bad},\"Has, comma\",minus one", lines[1]);
        Assert.Equal(2, lines.Length);
    }

    [Fact]
    public async Task Import_WithNoRejectedRows_HasNoRejectedFile()
    {
        var result = await ImportAsync($"Sku,Name,QuantityOnHand\n{Sku()},Clean,5\n");

        var response = await _client.GetAsync($"/api/imports/{result.ImportId}/rejected");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Import_IsRecordedInHistoryWithWhoUploadedIt()
    {
        var manager = _factory.CreateClientAs("Manager", name: "Ivy Importer");
        var response = await manager.ImportProductsAsync($"Sku,Name,QuantityOnHand\n{Sku()},History,5\n{Sku()},Bad,x\n", "stock-count.csv");
        var result = await response.ReadAsync<ImportResult>();

        var history = await _client.GetFromJsonAsync<List<ImportBatch>>("/api/imports", ApiFactory.Json);

        var batch = history!.Single(b => b.Id == result.ImportId);
        Assert.Equal(("stock-count.csv", "Ivy Importer"), (batch.FileName, batch.UploadedBy));
        Assert.Equal((2, 1, 1), (batch.TotalRows, batch.InsertedCount, batch.RejectedCount));
    }

    // ----- Files that are refused outright -----

    [Theory]
    [InlineData("Name,Price\nWidget,5\n", "INVALID_HEADER")]
    [InlineData("Sku,Name\nABC,No quantity column\n", "INVALID_HEADER")]
    [InlineData("Sku,Name,QuantityOnHand\n", "EMPTY_FILE")]
    [InlineData("", "EMPTY_FILE")]
    public async Task Import_RefusesAFileItCannotRead(string csv, string expectedCode)
    {
        var before = _factory.Files.NamesIn(FileContainers.Imports).Count();

        var response = await _client.ImportProductsAsync(csv);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(expectedCode, (await response.ReadAsync<ErrorBody>()).Code);
        Assert.Equal(before, _factory.Files.NamesIn(FileContainers.Imports).Count());
    }

    [Fact]
    public async Task Import_RefusesANonCsvFileName()
    {
        var response = await _client.ImportProductsAsync("Sku,QuantityOnHand\nA,1\n", "products.xlsx");

        Assert.Equal("NOT_A_CSV", (await response.ReadAsync<ErrorBody>()).Code);
    }

    [Fact]
    public async Task Import_RefusesBinaryContentNamedCsv()
    {
        var response = await _client.UploadAsync("/api/imports/products", "products.csv", new byte[] { 0x50, 0x4B, 0x03, 0x04, 0x00, 0x00 });

        Assert.Equal("NOT_A_CSV", (await response.ReadAsync<ErrorBody>()).Code);
    }

    [Fact]
    public async Task Import_RefusesMoreThanFiveThousandRows()
    {
        var csv = "Sku,Name,QuantityOnHand\n" + string.Concat(Enumerable.Range(0, 5001).Select(i => $"BULK-{i},Bulk {i},1\n"));

        var response = await _client.ImportProductsAsync(csv);

        Assert.Equal("TOO_MANY_ROWS", (await response.ReadAsync<ErrorBody>()).Code);
        Assert.DoesNotContain((await _client.GetFromJsonAsync<List<Product>>("/api/products", ApiFactory.Json))!, p => p.Sku == "BULK-0");
    }

    [Fact]
    public async Task Import_RefusesAFileOverOneMegabyte()
    {
        var csv = "Sku,Name,QuantityOnHand\n" + new string('x', 1024 * 1024);

        var response = await _client.ImportProductsAsync(csv);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("FILE_TOO_LARGE", (await response.ReadAsync<ErrorBody>()).Code);
    }

    // ----- Who may do what -----

    [Fact]
    public async Task Import_IsForManagersOnly()
    {
        const string csv = "Sku,Name,QuantityOnHand\nROLE-CHECK,Role Check,1\n";

        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateAnonymousClient().ImportProductsAsync(csv)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _factory.CreateClientAs("Viewer").ImportProductsAsync(csv)).StatusCode);
    }

    [Fact]
    public async Task ImportHistoryAndFiles_AreForSignedInViewersAndManagers()
    {
        var result = await ImportAsync($"Sku,Name,QuantityOnHand\n{Sku()},Visible,5\n");
        var guest = _factory.CreateAnonymousClient();
        var viewer = _factory.CreateClientAs("Viewer");

        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.GetAsync("/api/imports")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.GetAsync($"/api/imports/{result.ImportId}/original")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync("/api/imports")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync($"/api/imports/{result.ImportId}/original")).StatusCode);
    }

    [Fact]
    public async Task Template_IsPublicAndImportsCleanly()
    {
        var template = await _factory.CreateAnonymousClient().GetStringAsync("/api/imports/template");

        var result = await ImportAsync(template);

        Assert.Equal(0, result.Rejected);
        Assert.Equal(2, result.TotalRows);
    }
}
