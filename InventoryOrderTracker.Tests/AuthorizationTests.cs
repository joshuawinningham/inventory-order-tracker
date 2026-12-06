using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using InventoryOrderTracker.Api.Models;

namespace InventoryOrderTracker.Tests;

public class AuthorizationTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;
    private readonly HttpClient _guest;
    private readonly HttpClient _viewer;
    private readonly HttpClient _manager;

    public AuthorizationTests(ApiFactory factory)
    {
        _factory = factory;
        _guest = factory.CreateAnonymousClient();
        _viewer = factory.CreateClientAs("Viewer");
        _manager = factory.CreateClientAs("Manager");
    }

    private static readonly object NewProduct = new { name = "Role Test", sku = "ROLE-TEST", quantityOnHand = 1, reorderThreshold = 0 };

    // ----- Guests: browse only -----

    [Theory]
    [InlineData("/api/products")]
    [InlineData("/api/products/1")]
    [InlineData("/api/products/low-stock")]
    [InlineData("/api/orders")]
    [InlineData("/api/orders/1")]
    [InlineData("/api/orders/1/history")]
    [InlineData("/api/reports/product-demand")]
    [InlineData("/health")]
    public async Task Guest_CanBrowse(string url)
    {
        var response = await _guest.GetAsync(url);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Guest_CannotChangeAnything()
    {
        var responses = new[]
        {
            await _guest.PostAsJsonAsync("/api/products", NewProduct),
            await _guest.PutAsJsonAsync("/api/products/1", NewProduct),
            await _guest.CreateOrderAsync((1, 1)),
            await _guest.AdvanceStatusAsync(1),
        };

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode));
        Assert.Equal("UNAUTHENTICATED", (await responses[0].ReadAsync<ErrorBody>()).Code);
    }

    // ----- Viewers: browse only, but signed in -----

    [Fact]
    public async Task Viewer_CanBrowse()
    {
        Assert.Equal(HttpStatusCode.OK, (await _viewer.GetAsync("/api/products")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _viewer.GetAsync("/api/orders")).StatusCode);
    }

    [Fact]
    public async Task Viewer_CannotChangeAnything()
    {
        var before = await _viewer.GetProductAsync(1);
        var responses = new[]
        {
            await _viewer.PostAsJsonAsync("/api/products", NewProduct),
            await _viewer.PutAsJsonAsync("/api/products/1", NewProduct),
            await _viewer.CreateOrderAsync((1, 1)),
            await _viewer.AdvanceStatusAsync(1),
        };

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode));
        Assert.Equal("FORBIDDEN", (await responses[0].ReadAsync<ErrorBody>()).Code);
        // Nothing was written: the rejected order did not take stock
        Assert.Equal(before.QuantityOnHand, (await _viewer.GetProductAsync(1)).QuantityOnHand);
    }

    // ----- Managers: everything -----

    [Fact]
    public async Task Manager_CanCreateOrdersChangeStatusAndEditProducts()
    {
        var product = await _manager.CreateProductAsync(quantityOnHand: 5);

        var edited = await _manager.PutAsJsonAsync($"/api/products/{product.Id}", new
        {
            name = product.Name, sku = product.Sku, quantityOnHand = 9, reorderThreshold = 2
        });
        var order = await _manager.CreateOrderAsync((product.Id, 1));
        var advanced = await _manager.AdvanceStatusAsync((await order.ReadAsync<Order>()).Id);

        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        Assert.Equal(HttpStatusCode.Created, order.StatusCode);
        Assert.Equal(HttpStatusCode.OK, advanced.StatusCode);
    }

    // ----- Signed in, but not entitled -----

    [Fact]
    public async Task SignedInUserWithNoRole_IsTreatedLikeAGuestForReadsAndRefusedWrites()
    {
        var noRole = _factory.CreateClientAs(role: null);

        Assert.Equal(HttpStatusCode.OK, (await noRole.GetAsync("/api/products")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await noRole.PostAsJsonAsync("/api/products", NewProduct)).StatusCode);
    }

    [Fact]
    public async Task UnknownRole_GrantsNothing()
    {
        var admin = _factory.CreateClientAs("Admin");

        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsJsonAsync("/api/products", NewProduct)).StatusCode);
    }

    [Fact]
    public async Task ManagerToken_WithoutTheApiScope_IsRefused()
    {
        var client = _factory.CreateClientWithToken(TestTokens.Create("Manager", scope: "some.other.scope"));

        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/products", NewProduct)).StatusCode);
    }

    // ----- Tokens the API must not trust -----

    public static TheoryData<string, string> UntrustedTokens => new()
    {
        { "expired", TestTokens.Create("Manager", expires: DateTime.UtcNow.AddMinutes(-30)) },
        { "issued for another application", TestTokens.Create("Manager", audience: "33333333-3333-3333-3333-333333333333") },
        { "issued by another tenant", TestTokens.Create("Manager", issuer: "https://login.microsoftonline.com/99999999-9999-9999-9999-999999999999/v2.0") },
        { "signed with a key Entra does not publish", TestTokens.Create("Manager", signedWithUntrustedKey: true) },
        { "not a token at all", "not-a-jwt" },
    };

    [Theory]
    [MemberData(nameof(UntrustedTokens))]
    public async Task ManagerToken_ThatFailsValidation_IsRejected(string reason, string token)
    {
        var client = _factory.CreateClientWithToken(token);

        var response = await client.PostAsJsonAsync("/api/products", NewProduct);

        Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, $"A token that is {reason} was accepted.");
    }

    // ----- /api/me -----

    [Fact]
    public async Task Me_ReportsWhatEachCallerMayDo()
    {
        async Task<JsonElement> MeAsync(HttpClient client) =>
            JsonDocument.Parse(await client.GetStringAsync("/api/me")).RootElement;

        var guest = await MeAsync(_guest);
        var viewer = await MeAsync(_viewer);
        var manager = await MeAsync(_factory.CreateClientAs("Manager", name: "Morgan Manager"));

        Assert.False(guest.GetProperty("isAuthenticated").GetBoolean());
        Assert.False(guest.GetProperty("canView").GetBoolean());

        Assert.True(viewer.GetProperty("canView").GetBoolean());
        Assert.False(viewer.GetProperty("canManage").GetBoolean());

        Assert.True(manager.GetProperty("canManage").GetBoolean());
        Assert.Equal("Morgan Manager", manager.GetProperty("name").GetString());
    }
}
