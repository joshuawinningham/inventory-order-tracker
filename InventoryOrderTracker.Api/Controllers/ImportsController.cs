using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Text;
using InventoryOrderTracker.Api.Auth;
using InventoryOrderTracker.Api.Data;
using InventoryOrderTracker.Api.Imports;
using InventoryOrderTracker.Api.Models;
using InventoryOrderTracker.Api.Storage;

namespace InventoryOrderTracker.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class ImportsController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly IFileStore _files;
    private readonly ProductImportService _imports;

    public ImportsController(AppDbContext db, IFileStore files, ProductImportService imports)
    {
        _db = db;
        _files = files;
        _imports = imports;
    }

    /// <summary>
    /// Imports products and stock levels from a CSV file. Good rows are applied and bad
    /// rows are reported; one bad row does not block the rest.
    /// </summary>
    [HttpPost("products")]
    [Authorize(Policy = Policies.CanManage)]
    [RequestSizeLimit(ProductImportService.MaxFileBytes + 64 * 1024)]   // room for the multipart envelope
    public async Task<ActionResult<ImportResult>> ImportProducts(IFormFile? file, CancellationToken ct)
    {
        if (file is null)
            return BadRequest(new { message = "Choose a CSV file to import.", code = "FILE_REQUIRED" });
        if (!Path.GetExtension(file.FileName).Equals(".csv", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { message = "The file must be a .csv file.", code = "NOT_A_CSV" });
        if (file.Length > ProductImportService.MaxFileBytes)
            return BadRequest(new { message = "The file is larger than 1 MB.", code = "FILE_TOO_LARGE" });

        using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer, ct);

        try
        {
            var fileName = Path.GetFileName(file.FileName);
            return await _imports.ImportAsync(fileName, buffer.ToArray(), User.DisplayName(), ct);
        }
        catch (ImportFileException e)
        {
            return BadRequest(new { message = e.Message, code = e.Code });
        }
        catch (DbUpdateException)
        {
            // Another request created one of the same SKUs while this import was running.
            return Conflict(new { message = "Products changed while the import was running. Nothing was imported; try again.", code = "IMPORT_CONFLICT" });
        }
    }

    [HttpGet]
    [Authorize(Policy = Policies.CanView)]
    public async Task<ActionResult<List<ImportBatch>>> GetHistory(CancellationToken ct) =>
        await _db.ImportBatches.OrderByDescending(b => b.UploadedAt).Take(50).ToListAsync(ct);

    /// <summary>The file exactly as it was uploaded.</summary>
    [HttpGet("{id}/original")]
    [Authorize(Policy = Policies.CanView)]
    public Task<IActionResult> GetOriginal(int id, CancellationToken ct) => Download(id, "original.csv", ct);

    /// <summary>The rows that were not applied, each with its row number and the reasons.</summary>
    [HttpGet("{id}/rejected")]
    [Authorize(Policy = Policies.CanView)]
    public Task<IActionResult> GetRejected(int id, CancellationToken ct) => Download(id, "rejected.csv", ct);

    [HttpGet("template")]
    [AllowAnonymous]
    public IActionResult GetTemplate() =>
        File(Encoding.UTF8.GetBytes(ProductImportService.Template), "text/csv", "product-import-template.csv");

    private async Task<IActionResult> Download(int id, string blob, CancellationToken ct)
    {
        var batch = await _db.ImportBatches.FindAsync(new object[] { id }, ct);
        if (batch is null)
            return NotFound();

        var stream = await _files.OpenReadAsync(FileContainers.Imports, $"{batch.BlobPrefix}/{blob}", ct);
        if (stream is null)
            return NotFound();

        var name = Path.GetFileNameWithoutExtension(batch.FileName);
        return File(stream, "text/csv", blob == "original.csv" ? $"{name}.csv" : $"{name}-rejected.csv");
    }
}
