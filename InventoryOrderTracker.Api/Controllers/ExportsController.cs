using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CsvHelper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using InventoryOrderTracker.Api.Auth;
using InventoryOrderTracker.Api.Data;
using InventoryOrderTracker.Api.Models;
using InventoryOrderTracker.Api.Storage;

namespace InventoryOrderTracker.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize(Policy = Policies.CanView)]
public partial class ExportsController : ControllerBase
{
    private const string Folder = "orders/";

    private readonly AppDbContext _db;
    private readonly IFileStore _files;

    public ExportsController(AppDbContext db, IFileStore files)
    {
        _db = db;
        _files = files;
    }

    /// <summary>
    /// Writes the matching orders to a CSV file, one row per order line, keeps a copy in
    /// Blob Storage and returns the file.
    /// </summary>
    [HttpPost("orders")]
    public async Task<IActionResult> ExportOrders(
        [FromQuery] OrderStatus? status, [FromQuery] DateTime? from, [FromQuery] DateTime? to, CancellationToken ct)
    {
        if (from > to)
            return BadRequest(new { message = "'from' must not be after 'to'.", code = "INVALID_PERIOD" });

        var query = _db.Orders.AsNoTracking().AsQueryable();
        if (status.HasValue) query = query.Where(o => o.Status == status.Value);
        if (from.HasValue) query = query.Where(o => o.CreatedAt >= from.Value.ToUniversalTime());
        if (to.HasValue) query = query.Where(o => o.CreatedAt < to.Value.ToUniversalTime());

        var lines = await query
            .OrderBy(o => o.CreatedAt).ThenBy(o => o.Id)
            .SelectMany(o => o.Items, (o, i) => new
            {
                o.Id, o.CustomerName, o.Status, o.CreatedAt, o.UpdatedAt,
                i.Product.Sku, ProductName = i.Product.Name, i.Quantity,
            })
            .ToListAsync(ct);

        using var buffer = new MemoryStream();
        await using (var writer = new StreamWriter(buffer, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), leaveOpen: true))
        await using (var csv = new CsvWriter(writer, CultureInfo.InvariantCulture))
        {
            foreach (var header in new[] { "OrderId", "CustomerName", "Status", "CreatedAtUtc", "UpdatedAtUtc", "Sku", "ProductName", "Quantity" })
                csv.WriteField(header);
            await csv.NextRecordAsync();

            foreach (var line in lines)
            {
                csv.WriteField(line.Id);
                csv.WriteField(SafeText(line.CustomerName));
                csv.WriteField(line.Status.ToString());
                csv.WriteField(line.CreatedAt.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));
                csv.WriteField(line.UpdatedAt.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));
                csv.WriteField(SafeText(line.Sku));
                csv.WriteField(SafeText(line.ProductName));
                csv.WriteField(line.Quantity);
                await csv.NextRecordAsync();
            }
        }

        var now = DateTime.UtcNow;
        var fileName = $"orders-{now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..8]}.csv";
        buffer.Position = 0;
        await _files.SaveAsync(FileContainers.Exports, $"{Folder}{now:yyyy/MM}/{fileName}", buffer, "text/csv", ct);

        return File(buffer.ToArray(), "text/csv", fileName);
    }

    /// <summary>The most recent exports still kept in storage, newest first.</summary>
    [HttpGet]
    public async Task<IActionResult> GetRecent(CancellationToken ct)
    {
        var files = await _files.ListAsync(FileContainers.Exports, Folder, ct);
        return Ok(files
            .OrderByDescending(f => f.CreatedAt)
            .Take(20)
            .Select(f => new { name = f.Name[Folder.Length..], sizeBytes = f.SizeBytes, createdAt = f.CreatedAt.UtcDateTime }));
    }

    [HttpGet("{year}/{month}/{fileName}")]
    public async Task<IActionResult> Download(string year, string month, string fileName, CancellationToken ct)
    {
        // Only names this controller generates are ever looked up in storage.
        var name = $"{year}/{month}/{fileName}";
        if (!ExportName().IsMatch(name))
            return NotFound();

        var stream = await _files.OpenReadAsync(FileContainers.Exports, Folder + name, ct);
        return stream is null ? NotFound() : File(stream, "text/csv", fileName);
    }

    [GeneratedRegex(@"^\d{4}/\d{2}/orders-\d{8}-\d{6}-[0-9a-f]{8}\.csv$")]
    private static partial Regex ExportName();

    /// <summary>
    /// A cell that starts with =, +, - or @ is run as a formula by spreadsheet programs.
    /// Customer and product names are typed by users, so such values get a leading apostrophe.
    /// </summary>
    private static string SafeText(string value) =>
        value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r' ? "'" + value : value;
}
