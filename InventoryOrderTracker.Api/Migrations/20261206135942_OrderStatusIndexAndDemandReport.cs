using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace InventoryOrderTracker.Api.Migrations
{
    /// <inheritdoc />
    public partial class OrderStatusIndexAndDemandReport : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_Orders_Status_CreatedAt",
                table: "Orders",
                columns: new[] { "Status", "CreatedAt" },
                descending: new[] { false, true })
                .Annotation("SqlServer:Include", new[] { "CustomerName", "UpdatedAt" });

            // EF Core has no model for stored procedures, so this one is plain T-SQL.
            migrationBuilder.Sql(DemandReportProcedure);
        }

        private const string DemandReportProcedure = """
            CREATE OR ALTER PROCEDURE dbo.usp_ProductDemandReport
                @FromUtc datetime2,
                @ToUtc   datetime2
            AS
            BEGIN
                SET NOCOUNT ON;

                DECLARE @Days decimal(9, 4) = DATEDIFF(SECOND, @FromUtc, @ToUtc) / 86400.0;

                WITH Demand AS (
                    SELECT oi.ProductId,
                           COUNT(DISTINCT o.Id) AS OrderCount,
                           SUM(oi.Quantity)     AS UnitsOrdered,
                           SUM(CASE WHEN o.Status IN (N'Pending', N'Processing')
                                    THEN oi.Quantity ELSE 0 END) AS UnitsAwaitingShipment
                    FROM dbo.Orders AS o
                    JOIN dbo.OrderItems AS oi ON oi.OrderId = o.Id
                    WHERE o.CreatedAt >= @FromUtc AND o.CreatedAt < @ToUtc
                    GROUP BY oi.ProductId
                )
                SELECT p.Id AS ProductId,
                       p.Sku,
                       p.Name,
                       p.QuantityOnHand,
                       p.ReorderThreshold,
                       COALESCE(d.OrderCount, 0)            AS OrderCount,
                       COALESCE(d.UnitsOrdered, 0)          AS UnitsOrdered,
                       COALESCE(d.UnitsAwaitingShipment, 0) AS UnitsAwaitingShipment,
                       -- Stock on hand divided by average daily demand; NULL when nothing was ordered.
                       CAST(p.QuantityOnHand * @Days / NULLIF(d.UnitsOrdered, 0) AS decimal(9, 1)) AS DaysOfCover,
                       DENSE_RANK() OVER (ORDER BY COALESCE(d.UnitsOrdered, 0) DESC) AS DemandRank
                FROM dbo.Products AS p
                LEFT JOIN Demand AS d ON d.ProductId = p.Id
                ORDER BY DemandRank, p.Sku;
            END
            """;

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP PROCEDURE IF EXISTS dbo.usp_ProductDemandReport;");

            migrationBuilder.DropIndex(
                name: "IX_Orders_Status_CreatedAt",
                table: "Orders");
        }
    }
}
