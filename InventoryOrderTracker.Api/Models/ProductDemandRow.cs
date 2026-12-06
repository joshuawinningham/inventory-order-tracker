namespace InventoryOrderTracker.Api.Models;

/// <summary>
/// One row of dbo.usp_ProductDemandReport. Not a table: EF Core maps it as a keyless
/// type so the stored procedure's result set can be read into it.
/// </summary>
public class ProductDemandRow
{
    public int ProductId { get; set; }
    public string Sku { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int QuantityOnHand { get; set; }
    public int ReorderThreshold { get; set; }

    /// <summary>Orders in the period that include this product.</summary>
    public int OrderCount { get; set; }
    public int UnitsOrdered { get; set; }

    /// <summary>Units on orders that are still Pending or Processing.</summary>
    public int UnitsAwaitingShipment { get; set; }

    /// <summary>Days the stock on hand lasts at the period's average daily demand; null when nothing was ordered.</summary>
    public decimal? DaysOfCover { get; set; }

    /// <summary>1 = most units ordered in the period. Ties share a rank.</summary>
    public long DemandRank { get; set; }
}
