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
public class OrdersController : ControllerBase
{
    private readonly AppDbContext _db;

    public OrdersController(AppDbContext db)
    {
        _db = db;
    }

    [HttpGet]
    [AllowAnonymous]
    public async Task<ActionResult<List<Order>>> GetOrders([FromQuery] OrderStatus? status)
    {
        var query = _db.Orders
            .Include(o => o.Items)
            .AsQueryable();

        if (status.HasValue)
            query = query.Where(o => o.Status == status.Value);

        var orders = await query
            .OrderByDescending(o => o.CreatedAt)
            .ToListAsync();

        return Ok(orders);
    }

    [HttpGet("{id}")]
    [AllowAnonymous]
    public async Task<ActionResult<Order>> GetOrder(int id)
    {
        var order = await _db.Orders
            .Include(o => o.Items)
                .ThenInclude(i => i.Product)
            .Include(o => o.StatusHistory.OrderBy(h => h.ChangedAt))
            .AsSplitQuery()
            .FirstOrDefaultAsync(o => o.Id == id);

        if (order == null)
            return NotFound();

        return Ok(order);
    }

    [HttpPost]
    [Authorize(Policy = Policies.CanManage)]
    public async Task<ActionResult<Order>> CreateOrder(CreateOrderDto dto)
    {
        // The retrying execution strategy has to own the whole transaction so that a
        // transient failure replays every statement, not only the one that failed.
        var strategy = _db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(() => CreateOrderInTransaction(dto));
    }

    private async Task<ActionResult<Order>> CreateOrderInTransaction(CreateOrderDto dto)
    {
        _db.ChangeTracker.Clear();
        await using var transaction = await _db.Database.BeginTransactionAsync();

        var now = DateTime.UtcNow;

        // Each line is checked and deducted by a single UPDATE ... WHERE QuantityOnHand >= @qty.
        // Reading the quantity first and writing it back would let two concurrent orders
        // both pass the check and oversell. Lines are taken in product order so that two
        // orders for the same products lock them in the same sequence.
        foreach (var item in dto.Items.OrderBy(i => i.ProductId))
        {
            var deducted = await _db.Products
                .Where(p => p.Id == item.ProductId && p.QuantityOnHand >= item.Quantity)
                .ExecuteUpdateAsync(update => update
                    .SetProperty(p => p.QuantityOnHand, p => p.QuantityOnHand - item.Quantity)
                    .SetProperty(p => p.UpdatedAt, now));

            if (deducted == 1)
                continue;

            // Leaving without committing rolls back any lines already deducted.
            var product = await _db.Products.AsNoTracking().FirstOrDefaultAsync(p => p.Id == item.ProductId);
            if (product == null)
                return BadRequest(new { message = $"Product with ID {item.ProductId} not found.", code = "PRODUCT_NOT_FOUND" });

            return BadRequest(new { message = $"Insufficient stock for '{product.Name}'. Available: {product.QuantityOnHand}, Requested: {item.Quantity}.", code = "INSUFFICIENT_STOCK" });
        }

        // Track the products (with their new quantities) so the response includes them.
        var productIds = dto.Items.Select(i => i.ProductId).Distinct().ToList();
        await _db.Products.Where(p => productIds.Contains(p.Id)).LoadAsync();

        var orderItems = dto.Items
            .Select(i => new OrderItem { ProductId = i.ProductId, Quantity = i.Quantity })
            .ToList();

        var order = new Order
        {
            CustomerName = dto.CustomerName,
            Status = OrderStatus.Pending,
            CreatedAt = now,
            UpdatedAt = now,
            Items = orderItems,
            StatusHistory = new List<StatusHistory>
            {
                new StatusHistory
                {
                    OldStatus = OrderStatus.Pending,
                    NewStatus = OrderStatus.Pending,
                    ChangedAt = now,
                    Note = "Order created"
                }
            }
        };

        _db.Orders.Add(order);
        await _db.SaveChangesAsync();
        await transaction.CommitAsync();

        return CreatedAtAction(nameof(GetOrder), new { id = order.Id }, order);
    }

    [HttpPut("{id}/status")]
    [Authorize(Policy = Policies.CanManage)]
    public async Task<ActionResult<Order>> UpdateOrderStatus(int id, UpdateOrderStatusDto dto)
    {
        var order = await _db.Orders
            .Include(o => o.StatusHistory)
            .FirstOrDefaultAsync(o => o.Id == id);

        if (order == null)
            return NotFound();

        if (order.Status == OrderStatus.Delivered)
            return BadRequest(new { message = "Order is already delivered and cannot be advanced further.", code = "ALREADY_DELIVERED" });

        var oldStatus = order.Status;
        var newStatus = (OrderStatus)((int)order.Status + 1);

        order.Status = newStatus;
        order.UpdatedAt = DateTime.UtcNow;

        order.StatusHistory.Add(new StatusHistory
        {
            OldStatus = oldStatus,
            NewStatus = newStatus,
            ChangedAt = DateTime.UtcNow,
            Note = dto.Note
        });

        await _db.SaveChangesAsync();

        return Ok(order);
    }

    [HttpGet("{id}/history")]
    [AllowAnonymous]
    public async Task<ActionResult<List<StatusHistory>>> GetOrderHistory(int id)
    {
        var orderExists = await _db.Orders.AnyAsync(o => o.Id == id);
        if (!orderExists)
            return NotFound();

        var history = await _db.StatusHistories
            .Where(h => h.OrderId == id)
            .OrderBy(h => h.ChangedAt)
            .ToListAsync();

        return Ok(history);
    }
}
