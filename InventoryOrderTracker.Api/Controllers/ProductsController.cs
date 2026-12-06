using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using InventoryOrderTracker.Api.Auth;
using InventoryOrderTracker.Api.Data;
using InventoryOrderTracker.Api.Models;
using InventoryOrderTracker.Api.Models.DTOs;

namespace InventoryOrderTracker.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class ProductsController : ControllerBase
{
    private readonly AppDbContext _db;

    public ProductsController(AppDbContext db)
    {
        _db = db;
    }

    [HttpGet]
    [AllowAnonymous]
    public async Task<ActionResult<List<Product>>> GetAll()
    {
        return await _db.Products.ToListAsync();
    }

    [HttpGet("{id}")]
    [AllowAnonymous]
    public async Task<ActionResult<Product>> GetById(int id)
    {
        var product = await _db.Products.FindAsync(id);
        if (product is null) return NotFound();
        return product;
    }

    [HttpPost]
    [Authorize(Policy = Policies.CanManage)]
    public async Task<ActionResult<Product>> Create(CreateProductDto dto)
    {
        if (await _db.Products.AnyAsync(p => p.Sku == dto.Sku))
            return SkuConflict(dto.Sku);

        var product = new Product
        {
            Name = dto.Name,
            Sku = dto.Sku,
            QuantityOnHand = dto.QuantityOnHand,
            ReorderThreshold = dto.ReorderThreshold,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        _db.Products.Add(product);
        await _db.SaveChangesAsync();

        return CreatedAtAction(nameof(GetById), new { id = product.Id }, product);
    }

    [HttpPut("{id}")]
    [Authorize(Policy = Policies.CanManage)]
    public async Task<ActionResult<Product>> Update(int id, UpdateProductDto dto)
    {
        var product = await _db.Products.FindAsync(id);
        if (product is null) return NotFound();

        if (await _db.Products.AnyAsync(p => p.Sku == dto.Sku && p.Id != id))
            return SkuConflict(dto.Sku);

        product.Name = dto.Name;
        product.Sku = dto.Sku;
        product.QuantityOnHand = dto.QuantityOnHand;
        product.ReorderThreshold = dto.ReorderThreshold;
        product.UpdatedAt = DateTime.UtcNow;

        await _db.SaveChangesAsync();

        return product;
    }

    [HttpGet("low-stock")]
    [AllowAnonymous]
    public async Task<ActionResult<List<Product>>> GetLowStock()
    {
        return await _db.Products
            .Where(p => p.QuantityOnHand <= p.ReorderThreshold)
            .ToListAsync();
    }

    private ConflictObjectResult SkuConflict(string sku) =>
        Conflict(new { message = $"A product with SKU '{sku}' already exists.", code = "DUPLICATE_SKU" });
}
