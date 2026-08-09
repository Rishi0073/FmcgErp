namespace FmcgErp.Domain;

/// <summary>
/// Current on-hand quantity per product / warehouse / batch. This is a running cache —
/// <see cref="StockLedger"/> is the append-only source of truth and can rebuild it.
/// </summary>
public class StockLevel
{
    public int Id { get; set; }
    public int CompanyId { get; set; }
    public int ProductId { get; set; }
    public int WarehouseId { get; set; }
    public int? BatchId { get; set; }

    /// <summary>Quantity in the product's base unit.</summary>
    public decimal Quantity { get; set; }

    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;

    public Product? Product { get; set; }
    public Warehouse? Warehouse { get; set; }
    public Batch? Batch { get; set; }
}

/// <summary>Append-only record of every stock movement. Never updated, never deleted.</summary>
public class StockLedger
{
    public long Id { get; set; }
    public int CompanyId { get; set; }
    public int ProductId { get; set; }
    public int WarehouseId { get; set; }
    public int? BatchId { get; set; }

    public StockMovementType MovementType { get; set; }
    /// <summary>Signed: positive adds stock, negative removes it.</summary>
    public decimal QuantityChange { get; set; }
    /// <summary>On-hand quantity after this movement was applied.</summary>
    public decimal BalanceAfter { get; set; }

    public decimal UnitCost { get; set; }

    /// <summary>Document type that caused the movement, e.g. "SalesInvoice".</summary>
    public string? ReferenceType { get; set; }
    public long? ReferenceId { get; set; }
    public string? ReferenceNumber { get; set; }

    public int? PartyId { get; set; }
    public int? UserId { get; set; }
    public string? Notes { get; set; }

    public DateTime MovedAtUtc { get; set; } = DateTime.UtcNow;

    public Product? Product { get; set; }
}
