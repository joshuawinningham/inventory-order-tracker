using System.Net;
using System.Net.Http.Json;
using System.Text;
using InventoryOrderTracker.Api.Models;
using InventoryOrderTracker.Api.Storage;

namespace InventoryOrderTracker.Tests;

public class AttachmentsApiTests : IClassFixture<ApiFactory>
{
    private static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj\n<< /Type /Catalog >>\nendobj\n%%EOF\n");
    private static readonly byte[] Png = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52 };
    private static readonly byte[] Jpeg = { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46 };

    private readonly ApiFactory _factory;
    private readonly HttpClient _client;

    public AttachmentsApiTests(ApiFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    private async Task<int> NewOrderIdAsync()
    {
        var product = await _client.CreateProductAsync(quantityOnHand: 5);
        return (await (await _client.CreateOrderAsync((product.Id, 1))).ReadAsync<Order>()).Id;
    }

    private Task<HttpResponseMessage> AttachAsync(int orderId, string fileName, byte[] content, HttpClient? client = null) =>
        (client ?? _client).UploadAsync($"/api/orders/{orderId}/attachments", fileName, content);

    [Fact]
    public async Task Attach_StoresTheFileAndListsItOnTheOrder()
    {
        var orderId = await NewOrderIdAsync();
        var manager = _factory.CreateClientAs("Manager", name: "Paula Packer");

        var response = await AttachAsync(orderId, "packing-slip.pdf", Pdf, manager);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var attachment = await response.ReadAsync<OrderAttachment>();
        Assert.Equal(("packing-slip.pdf", "application/pdf", (long)Pdf.Length, "Paula Packer"),
            (attachment.FileName, attachment.ContentType, attachment.SizeBytes, attachment.UploadedBy));

        var listed = await _client.GetFromJsonAsync<List<OrderAttachment>>($"/api/orders/{orderId}/attachments", ApiFactory.Json);
        Assert.Equal(attachment.Id, Assert.Single(listed!).Id);

        var stored = Assert.Single(_factory.Files.NamesIn(FileContainers.Attachments), n => n.StartsWith($"orders/{orderId}/"));
        Assert.Equal(Pdf, _factory.Files.Read(FileContainers.Attachments, stored));
    }

    [Fact]
    public async Task Download_ReturnsTheSameBytesAsADownloadWithItsNameAndType()
    {
        var orderId = await NewOrderIdAsync();
        var attachment = await (await AttachAsync(orderId, "dock-photo.png", Png)).ReadAsync<OrderAttachment>();

        var response = await _client.GetAsync($"/api/orders/{orderId}/attachments/{attachment.Id}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(Png, await response.Content.ReadAsByteArrayAsync());
        Assert.Equal("image/png", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal("dock-photo.png", response.Content.Headers.ContentDisposition.FileNameStar);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
    }

    [Fact]
    public async Task Attach_DecidesTheTypeFromTheContentNotTheName()
    {
        var orderId = await NewOrderIdAsync();

        // A JPEG uploaded with a .pdf name is stored as what it really is
        var attachment = await (await AttachAsync(orderId, "scan.pdf", Jpeg)).ReadAsync<OrderAttachment>();

        Assert.Equal(("scan.jpg", "image/jpeg"), (attachment.FileName, attachment.ContentType));
    }

    [Theory]
    [InlineData("invoice.pdf", "<html><script>alert(1)</script></html>")]
    [InlineData("setup.exe", "MZ\u0090\u0000")]
    [InlineData("notes.txt", "just some text")]
    public async Task Attach_RefusesAnythingThatIsNotReallyAPdfPngOrJpeg(string fileName, string content)
    {
        var orderId = await NewOrderIdAsync();

        var response = await AttachAsync(orderId, fileName, Encoding.Latin1.GetBytes(content));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("UNSUPPORTED_FILE_TYPE", (await response.ReadAsync<ErrorBody>()).Code);
        Assert.DoesNotContain(_factory.Files.NamesIn(FileContainers.Attachments), n => n.StartsWith($"orders/{orderId}/"));
    }

    [Fact]
    public async Task Attach_NeverUsesTheUploadedNameAsAStoragePath()
    {
        var orderId = await NewOrderIdAsync();

        var attachment = await (await AttachAsync(orderId, "../../imports/evil.pdf", Pdf)).ReadAsync<OrderAttachment>();

        Assert.Equal("evil.pdf", attachment.FileName);
        var stored = Assert.Single(_factory.Files.NamesIn(FileContainers.Attachments), n => n.StartsWith($"orders/{orderId}/"));
        Assert.Matches(@"^orders/\d+/[0-9a-f]{32}\.pdf$", stored);
    }

    [Fact]
    public async Task Attach_RefusesAFileOverFiveMegabytes()
    {
        var orderId = await NewOrderIdAsync();
        var big = new byte[5 * 1024 * 1024 + 1];
        Pdf.CopyTo(big, 0);

        var response = await AttachAsync(orderId, "big.pdf", big);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("FILE_TOO_LARGE", (await response.ReadAsync<ErrorBody>()).Code);
    }

    [Fact]
    public async Task Attach_StopsAtTenPerOrder()
    {
        var orderId = await NewOrderIdAsync();
        for (var i = 0; i < 10; i++)
            Assert.Equal(HttpStatusCode.Created, (await AttachAsync(orderId, $"slip-{i}.pdf", Pdf)).StatusCode);

        var eleventh = await AttachAsync(orderId, "slip-10.pdf", Pdf);

        Assert.Equal("TOO_MANY_ATTACHMENTS", (await eleventh.ReadAsync<ErrorBody>()).Code);
    }

    [Fact]
    public async Task Attach_ToAnUnknownOrder_Returns404()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await AttachAsync(999_999, "slip.pdf", Pdf)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/api/orders/999999/attachments")).StatusCode);
    }

    [Fact]
    public async Task Download_ThroughADifferentOrder_Returns404()
    {
        var orderId = await NewOrderIdAsync();
        var otherOrderId = await NewOrderIdAsync();
        var attachment = await (await AttachAsync(orderId, "slip.pdf", Pdf)).ReadAsync<OrderAttachment>();

        var response = await _client.GetAsync($"/api/orders/{otherOrderId}/attachments/{attachment.Id}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Delete_RemovesTheRowAndTheStoredFile()
    {
        var orderId = await NewOrderIdAsync();
        var attachment = await (await AttachAsync(orderId, "slip.pdf", Pdf)).ReadAsync<OrderAttachment>();

        var deleted = await _client.DeleteAsync($"/api/orders/{orderId}/attachments/{attachment.Id}");

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Empty((await _client.GetFromJsonAsync<List<OrderAttachment>>($"/api/orders/{orderId}/attachments", ApiFactory.Json))!);
        Assert.DoesNotContain(_factory.Files.NamesIn(FileContainers.Attachments), n => n.StartsWith($"orders/{orderId}/"));
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/orders/{orderId}/attachments/{attachment.Id}")).StatusCode);
    }

    [Fact]
    public async Task Attachments_ViewersCanReadManagersCanChangeGuestsCanDoNeither()
    {
        var orderId = await NewOrderIdAsync();
        var attachment = await (await AttachAsync(orderId, "slip.pdf", Pdf)).ReadAsync<OrderAttachment>();
        var guest = _factory.CreateAnonymousClient();
        var viewer = _factory.CreateClientAs("Viewer");
        var url = $"/api/orders/{orderId}/attachments";

        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.GetAsync($"{url}/{attachment.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await AttachAsync(orderId, "slip.pdf", Pdf, guest)).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync($"{url}/{attachment.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await AttachAsync(orderId, "slip.pdf", Pdf, viewer)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.DeleteAsync($"{url}/{attachment.Id}")).StatusCode);
    }
}
