using FmcgErp.Data;
using FmcgErp.Domain;
using Microsoft.EntityFrameworkCore;

namespace FmcgErp.Core.Inventory;

public interface IStockService
{
    Task ApplyMovementAsync(AppDbContext db, StockMovement movement, CancellationToken ct = default);
    Task<decimal> GetOnHandAsync(AppDbContext db, int companyId, int productId, int warehouseId,
        CancellationToken ct = default);
}

public sealed class StockMovement
{
    public int CompanyId { get; init; }
    public int ProductId { get; init; }
    public int WarehouseId { get; init; }
    public int? BatchId { get; init; }
    public StockMovementType Type { get; init; }
    /// <summary>Signed quantity in the product's base unit; negative removes stock.</summary>
    public decimal QuantityChange { get; init; }
    public decimal UnitCost { get; init; }
    public string? ReferenceType { get; init; }
    public long? ReferenceId { get; init; }
    public string? ReferenceNumber { get; init; }
    public int? PartyId { get; init; }
    public int? UserId { get; init; }
    public string? Notes { get; init; }
    public DateTime? MovedAtUtc { get; init; }
}

public class StockService : IStockService
{
    /// <summary>
    /// Adjusts the on-hand cache and appends the matching ledger row. Both writes belong to the
    /// caller's transaction, so a failed invoice can never leave stock moved without a document
    /// behind it.
    /// </summary>
    public async Task ApplyMovementAsync(AppDbContext db, StockMovement movement,
        CancellationToken ct = default)
    {
        var level = await db.StockLevels.FirstOrDefaultAsync(
            s => s.CompanyId == movement.CompanyId
                 && s.ProductId == movement.ProductId
                 && s.WarehouseId == movement.WarehouseId
                 && s.BatchId == movement.BatchId,
            ct);

        if (level is null)
        {
            level = new StockLevel
            {
                CompanyId = movement.CompanyId,
                ProductId = movement.ProductId,
                WarehouseId = movement.WarehouseId,
                BatchId = movement.BatchId,
                Quantity = 0m,
            };
            db.StockLevels.Add(level);
        }

        level.Quantity += movement.QuantityChange;
        level.UpdatedAtUtc = DateTime.UtcNow;

        db.StockLedgers.Add(new StockLedger
        {
            CompanyId = movement.CompanyId,
            ProductId = movement.ProductId,
            WarehouseId = movement.WarehouseId,
            BatchId = movement.BatchId,
            MovementType = movement.Type,
            QuantityChange = movement.QuantityChange,
            BalanceAfter = level.Quantity,
            UnitCost = movement.UnitCost,
            ReferenceType = movement.ReferenceType,
            ReferenceId = movement.ReferenceId,
            ReferenceNumber = movement.ReferenceNumber,
            PartyId = movement.PartyId,
            UserId = movement.UserId,
            Notes = movement.Notes,
            MovedAtUtc = movement.MovedAtUtc ?? DateTime.UtcNow,
        });
    }

    public async Task<decimal> GetOnHandAsync(AppDbContext db, int companyId, int productId,
        int warehouseId, CancellationToken ct = default) =>
        await db.StockLevels
            .Where(s => s.CompanyId == companyId && s.ProductId == productId
                        && s.WarehouseId == warehouseId)
            .SumAsync(s => (decimal?)s.Quantity, ct) ?? 0m;
}
