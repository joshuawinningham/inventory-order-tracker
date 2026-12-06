using System.Net;
using System.Net.Http.Json;
using InventoryOrderTracker.Api.Models;

namespace InventoryOrderTracker.Tests;

public class ReportsApiTests : IClassFixture<ApiFactory>
{
    private readonly HttpClient _client;

    public ReportsApiTests(ApiFactory factory)
    {
        _client = factory.CreateClient();
    }

    private async Task<List<ProductDemandRow>> GetReportAsync(int days = 30) =>
        (await _client.GetFromJsonAsync<List<ProductDemandRow>>($"/api/reports/product-demand?days={days}", ApiFactory.Json))!;

    [Fact]
    public async Task ProductDemand_TotalsOrdersUnitsAndOpenUnitsPerProduct()
    {
        var product = await _client.CreateProductAsync(quantityOnHand: 100);
        var shipped = await (await _client.CreateOrderAsync((product.Id, 30))).ReadAsync<Order>();
        await _client.CreateOrderAsync((product.Id, 10));
        await _client.AdvanceStatusAsync(shipped.Id);   // Processing
        await _client.AdvanceStatusAsync(shipped.Id);   // Shipped

        var row = (await GetReportAsync()).Single(r => r.ProductId == product.Id);

        Assert.Equal(2, row.OrderCount);
        Assert.Equal(40, row.UnitsOrdered);
        Assert.Equal(10, row.UnitsAwaitingShipment);   // only the order still Pending
        Assert.Equal(60, row.QuantityOnHand);
        // 60 on hand at 40 units per 30 days lasts 45 days
        Assert.Equal(45.0m, row.DaysOfCover);
    }

    [Fact]
    public async Task ProductDemand_ListsProductsWithNoOrdersWithZeroDemand()
    {
        var product = await _client.CreateProductAsync(quantityOnHand: 5);

        var row = (await GetReportAsync()).Single(r => r.ProductId == product.Id);

        Assert.Equal(0, row.OrderCount);
        Assert.Equal(0, row.UnitsOrdered);
        Assert.Null(row.DaysOfCover);
    }

    [Fact]
    public async Task ProductDemand_RanksByUnitsOrderedWithTiesSharingARank()
    {
        var busy = await _client.CreateProductAsync(quantityOnHand: 5000);
        var quiet = await _client.CreateProductAsync(quantityOnHand: 5000);
        var alsoQuiet = await _client.CreateProductAsync(quantityOnHand: 5000);
        await _client.CreateOrderAsync((busy.Id, 4000));
        await _client.CreateOrderAsync((quiet.Id, 7));
        await _client.CreateOrderAsync((alsoQuiet.Id, 7));

        var report = await GetReportAsync();
        var rank = report.ToDictionary(r => r.ProductId, r => r.DemandRank);

        Assert.Equal(1, rank[busy.Id]);
        Assert.Equal(rank[quiet.Id], rank[alsoQuiet.Id]);
        Assert.True(rank[quiet.Id] > rank[busy.Id]);
        // The procedure returns rows already in rank order
        Assert.Equal(report.Select(r => r.DemandRank).OrderBy(r => r), report.Select(r => r.DemandRank));
    }

    [Fact]
    public async Task ProductDemand_IgnoresOrdersOutsideThePeriod()
    {
        // The demo data includes an order placed six days ago for Amoxicillin (product 1)
        var lastDay = (await GetReportAsync(days: 1)).Single(r => r.ProductId == 1);
        var lastMonth = (await GetReportAsync(days: 30)).Single(r => r.ProductId == 1);

        Assert.Equal(0, lastDay.UnitsOrdered);
        Assert.Equal(40, lastMonth.UnitsOrdered);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(366)]
    public async Task ProductDemand_RejectsAPeriodOutsideOneToThreeSixtyFiveDays(int days)
    {
        var response = await _client.GetAsync($"/api/reports/product-demand?days={days}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("INVALID_PERIOD", (await response.ReadAsync<ErrorBody>()).Code);
    }
}
