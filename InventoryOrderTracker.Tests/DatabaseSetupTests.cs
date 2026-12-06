using InventoryOrderTracker.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace InventoryOrderTracker.Tests;

/// <summary>The "--migrate" command the deploy script runs against Azure SQL.</summary>
public class DatabaseSetupTests : IAsyncLifetime
{
    private readonly string _databaseName = $"OrderTrackerTest_{Guid.NewGuid():N}";
    private string _connectionString = string.Empty;

    public async Task InitializeAsync() =>
        _connectionString = await TestSqlServer.CreateDatabaseAsync(_databaseName);

    public async Task DisposeAsync()
    {
        await using var db = NewContext();
        await db.Database.EnsureDeletedAsync();
    }

    private AppDbContext NewContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseSqlServer(_connectionString).Options);

    private IConfiguration Configuration() => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:DefaultConnection"] = _connectionString })
        .Build();

    [Fact]
    public async Task Migrate_BuildsTheSchemaAndDemoData_AndIsSafeToRepeat()
    {
        Assert.Equal(0, DatabaseSetup.RunCommand(new[] { "--migrate" }, Configuration()));
        Assert.Equal(0, DatabaseSetup.RunCommand(new[] { "--migrate" }, Configuration()));

        await using var db = NewContext();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.Equal(5, await db.Orders.CountAsync());
        Assert.NotEmpty(await db.Products.ToListAsync());
        // The stored procedure came with the migrations.
        Assert.NotEmpty(await db.ProductDemand
            .FromSqlInterpolated($"EXEC dbo.usp_ProductDemandReport @FromUtc = {DateTime.UtcNow.AddDays(-30)}, @ToUtc = {DateTime.UtcNow}")
            .ToListAsync());
    }

    [Fact]
    public void Migrate_WithoutAConnectionString_Fails()
    {
        var empty = new ConfigurationBuilder().Build();

        Assert.Equal(1, DatabaseSetup.RunCommand(new[] { "--migrate" }, empty));
    }

    [Theory]
    [InlineData("app]; DROP TABLE Orders; --")]
    [InlineData("app name")]
    [InlineData("")]
    public void GrantApp_RejectsNamesThatAreNotPlainIdentifiers(string name)
    {
        Assert.Throws<ArgumentException>(() =>
            DatabaseSetup.RunCommand(new[] { "--migrate", "--grant-app", name }, Configuration()));
    }
}
