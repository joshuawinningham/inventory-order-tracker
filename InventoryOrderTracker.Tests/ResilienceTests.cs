using System.Net;
using InventoryOrderTracker.Api.Middleware;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace InventoryOrderTracker.Tests;

/// <summary>The API as deployed: no migrations at startup, and a database that is not answering.</summary>
public class OfflineDatabaseFactory : ApiFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        // Nothing listens on port 1, so every connection attempt fails at once.
        builder.UseSetting("ConnectionStrings:DefaultConnection",
            "Server=127.0.0.1,1;Database=Nowhere;User Id=nobody;Password=irrelevant;Connect Timeout=2;TrustServerCertificate=True");
        builder.UseSetting("Database:MigrateOnStartup", "false");
        builder.UseSetting("Database:MaxRetryCount", "0");
    }
}

public class OfflineDatabaseTests : IClassFixture<OfflineDatabaseFactory>
{
    private readonly OfflineDatabaseFactory _factory;

    public OfflineDatabaseTests(OfflineDatabaseFactory factory) => _factory = factory;

    [Fact]
    public async Task Api_StartsAndReportsHealthy_WithoutTouchingTheDatabase()
    {
        var response = await _factory.CreateAnonymousClient().GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Request_WhenDatabaseIsUnreachable_Returns503WithRetryAfter()
    {
        var response = await _factory.CreateAnonymousClient().GetAsync("/api/products");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.NotNull(response.Headers.RetryAfter);
        Assert.Equal("DATABASE_UNAVAILABLE", (await response.ReadAsync<ErrorBody>()).Code);
    }

    [Fact]
    public async Task Me_DoesNotNeedTheDatabase()
    {
        var response = await _factory.CreateClientAs("Viewer").GetAsync("/api/me");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}

public class DatabaseUnavailableDetectionTests
{
    [Fact]
    public void RetriesRunningOut_CountsAsUnavailable() =>
        Assert.True(ExceptionMiddleware.IsDatabaseUnavailable(
            new RetryLimitExceededException("gave up", new TimeoutException())));

    [Fact]
    public void RejectedWrite_IsNotMistakenForAnOutage() =>
        Assert.False(ExceptionMiddleware.IsDatabaseUnavailable(
            new DbUpdateException("constraint", new RetryLimitExceededException())));

    [Fact]
    public void OrdinaryBug_IsNotMistakenForAnOutage() =>
        Assert.False(ExceptionMiddleware.IsDatabaseUnavailable(new InvalidOperationException("bug")));
}

/// <summary>A deliberately tiny limit so the test can hit it.</summary>
public class RateLimitedFactory : ApiFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseSetting("RateLimiting:PermitLimit", "3");
    }
}

public class RateLimitingTests : IClassFixture<RateLimitedFactory>
{
    private readonly RateLimitedFactory _factory;

    public RateLimitingTests(RateLimitedFactory factory) => _factory = factory;

    [Fact]
    public async Task RequestsOverTheLimit_Get429_AndHealthIsNeverLimited()
    {
        var client = _factory.CreateAnonymousClient();

        for (var i = 0; i < 3; i++)
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/imports/template")).StatusCode);

        var rejected = await client.GetAsync("/api/imports/template");
        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
        Assert.NotNull(rejected.Headers.RetryAfter);
        Assert.Equal("RATE_LIMITED", (await rejected.ReadAsync<ErrorBody>()).Code);

        // Container Apps probes /health constantly; it must not be counted or refused.
        for (var i = 0; i < 10; i++)
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
    }
}
