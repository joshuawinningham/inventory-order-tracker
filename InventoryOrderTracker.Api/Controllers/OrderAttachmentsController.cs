using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using InventoryOrderTracker.Api.Auth;
using InventoryOrderTracker.Api.Data;
using InventoryOrderTracker.Api.Models;
using InventoryOrderTracker.Api.Storage;

namespace InventoryOrderTracker.Api.Controllers;

/// <summary>Files attached to an order, such as packing slips and delivery photos.</summary>
[ApiController]
[Route("api/orders/{orderId:int}/attachments")]
public class OrderAttachmentsController : ControllerBase
{
    public const int MaxFileBytes = 5 * 1024 * 1024;
    public const int MaxPerOrder = 10;

    private readonly AppDbContext _db;
    private readonly IFileStore _files;

    public OrderAttachmentsController(AppDbContext db, IFileStore files)
    {
        _db = db;
        _files = files;
    }

    [HttpGet]
    [Authorize(Policy = Policies.CanView)]
    public async Task<ActionResult<List<OrderAttachment>>> List(int orderId, CancellationToken ct)
    {
        if (!await _db.Orders.AnyAsync(o => o.Id == orderId, ct))
            return NotFound();

        return await _db.OrderAttachments
            .Where(a => a.OrderId == orderId)
            .OrderBy(a => a.UploadedAt)
            .ToListAsync(ct);
    }

    [HttpPost]
    [Authorize(Policy = Policies.CanManage)]
    [RequestSizeLimit(MaxFileBytes + 64 * 1024)]   // room for the multipart envelope
    public async Task<ActionResult<OrderAttachment>> Upload(int orderId, IFormFile? file, CancellationToken ct)
    {
        if (!await _db.Orders.AnyAsync(o => o.Id == orderId, ct))
            return NotFound();
        if (file is null || file.Length == 0)
            return BadRequest(new { message = "Choose a file to attach.", code = "FILE_REQUIRED" });
        if (file.Length > MaxFileBytes)
            return BadRequest(new { message = "Attachments can be up to 5 MB.", code = "FILE_TOO_LARGE" });
        if (await _db.OrderAttachments.CountAsync(a => a.OrderId == orderId, ct) >= MaxPerOrder)
            return BadRequest(new { message = $"An order can have up to {MaxPerOrder} attachments.", code = "TOO_MANY_ATTACHMENTS" });

        using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer, ct);

        // The type comes from the file's own first bytes, not from its name or from what
        // the browser claims, so a renamed executable or HTML page is refused.
        var type = FileType.Detect(buffer.GetBuffer().AsSpan(0, (int)buffer.Length));
        if (type is null)
            return BadRequest(new { message = "Attachments must be PDF, PNG or JPEG files.", code = "UNSUPPORTED_FILE_TYPE" });

        var attachment = new OrderAttachment
        {
            OrderId = orderId,
            FileName = CleanFileName(file.FileName, type.Extension),
            ContentType = type.ContentType,
            SizeBytes = buffer.Length,
            BlobName = $"orders/{orderId}/{Guid.NewGuid():N}{type.Extension}",
            UploadedBy = User.DisplayName(),
            UploadedAt = DateTime.UtcNow,
        };

        buffer.Position = 0;
        await _files.SaveAsync(FileContainers.Attachments, attachment.BlobName, buffer, attachment.ContentType, ct);

        _db.OrderAttachments.Add(attachment);
        await _db.SaveChangesAsync(ct);

        return CreatedAtAction(nameof(Download), new { orderId, id = attachment.Id }, attachment);
    }

    [HttpGet("{id:int}")]
    [Authorize(Policy = Policies.CanView)]
    public async Task<IActionResult> Download(int orderId, int id, CancellationToken ct)
    {
        var attachment = await _db.OrderAttachments.FirstOrDefaultAsync(a => a.Id == id && a.OrderId == orderId, ct);
        if (attachment is null)
            return NotFound();

        var stream = await _files.OpenReadAsync(FileContainers.Attachments, attachment.BlobName, ct);
        if (stream is null)
            return NotFound();

        Response.Headers.XContentTypeOptions = "nosniff";
        return File(stream, attachment.ContentType, attachment.FileName);
    }

    [HttpDelete("{id:int}")]
    [Authorize(Policy = Policies.CanManage)]
    public async Task<IActionResult> Delete(int orderId, int id, CancellationToken ct)
    {
        var attachment = await _db.OrderAttachments.FirstOrDefaultAsync(a => a.Id == id && a.OrderId == orderId, ct);
        if (attachment is null)
            return NotFound();

        _db.OrderAttachments.Remove(attachment);
        await _db.SaveChangesAsync(ct);
        await _files.DeleteAsync(FileContainers.Attachments, attachment.BlobName, ct);

        return NoContent();
    }

    /// <summary>Keeps only the name part, drops control characters, and makes the extension match the real type.</summary>
    private static string CleanFileName(string original, string extension)
    {
        var name = Path.GetFileNameWithoutExtension(original.Replace('\\', '/').Split('/').Last());
        name = new string(name.Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (name.Length == 0) name = "attachment";
        if (name.Length > 150) name = name[..150];
        return name + extension;
    }
}

public record FileType(string ContentType, string Extension)
{
    private static readonly (byte[] Signature, FileType Type)[] Known =
    {
        (new byte[] { 0x25, 0x50, 0x44, 0x46, 0x2D }, new FileType("application/pdf", ".pdf")),                    // %PDF-
        (new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, new FileType("image/png", ".png")),
        (new byte[] { 0xFF, 0xD8, 0xFF }, new FileType("image/jpeg", ".jpg")),
    };

    public static FileType? Detect(ReadOnlySpan<byte> content)
    {
        foreach (var (signature, type) in Known)
        {
            if (content.StartsWith(signature))
                return type;
        }
        return null;
    }
}
