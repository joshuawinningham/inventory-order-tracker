using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using InventoryOrderTracker.Api.Auth;
using InventoryOrderTracker.Api.Data;
using InventoryOrderTracker.Api.Models;

namespace InventoryOrderTracker.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class ReportsController : ControllerBase
{
    private readonly AppDbContext _db;

    public ReportsController(AppDbContext db)
    {
        _db = db;
    }

    /// <summary>
    /// Demand per product over the last <paramref name="days"/> days, ranked by units ordered.
    /// Computed in the database by the stored procedure dbo.usp_ProductDemandReport.
    /// </summary>
    [HttpGet("product-demand")]
    [AllowAnonymous]
    public async Task<ActionResult<List<ProductDemandRow>>> GetProductDemand([FromQuery] int days = 30)
    {
        if (days is < 1 or > 365)
            return BadRequest(new { message = "days must be between 1 and 365.", code = "INVALID_PERIOD" });

        var to = DateTime.UtcNow;
        var from = to.AddDays(-days);

        return await _db.ProductDemand
            .FromSqlInterpolated($"EXEC dbo.usp_ProductDemandReport @FromUtc = {from}, @ToUtc = {to}")
            .ToListAsync();
    }
}
