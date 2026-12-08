using FmcgErp.Core.Inventory;
using FmcgErp.Data;
using FmcgErp.Domain;
using Microsoft.EntityFrameworkCore;

namespace FmcgErp.Core.Billing;

/// <summary>One row of the Bill History list — never the full invoice, which is loaded on demand.</summary>
public sealed record BillHistoryRow(
    long Id,
    string InvoiceNumber,
    DateTime InvoiceDateUtc,
    string CustomerName,
    string? CustomerMobile,
    int ItemCount,
    decimal GrandTotal,
    decimal BalanceAmount,
    string PaymentSummary,
    InvoiceStatus Status)
{
    public bool IsOutstanding => Status == InvoiceStatus.Completed && BalanceAmount > 0m;
}

/// <summary>What the cashier typed into the Bill History search box and date filter.</summary>
public sealed record BillHistoryFilter(
    string? SearchText = null,
    DateOnly? From = null,
    DateOnly? To = null);

/// <summary>One line as it should read after the edit — same shape a fresh bill line takes.</summary>
public sealed class BillEditLine
{
    public int? ProductId { get; set; }
    public int? BatchId { get; set; }
    public bool IsQuickSale { get; set; }
    public BillLineOrigin Origin { get; set; } = BillLineOrigin.Catalog;
    public string ProductName { get; set; } = "";

    /// <summary>
    /// Carried through the edit so a bill printed in Hindi or Tamil still has its translated
    /// names afterwards. An untouched line keeps what the original sale snapshotted.
    /// </summary>
    public string? ProductNameHindi { get; set; }
    public string? ProductNameTamil { get; set; }

    public string? HsnCode { get; set; }
    public string UomCode { get; set; } = "PCS";
    public decimal Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal Mrp { get; set; }
    public decimal CostPrice { get; set; }
    public DiscountType DiscountType { get; set; }
    public decimal DiscountValue { get; set; }
    public decimal GstRate { get; set; }
    public decimal CessRate { get; set; }
    public bool IsPriceInclusiveOfTax { get; set; } = true;
}

/// <summary>Everything an authorized edit of a completed bill is allowed to change.</summary>
public sealed class BillEditRequest
{
    public int? CustomerId { get; set; }
    public string CustomerName { get; set; } = "Cash Customer";
    public string? CustomerMobile { get; set; }
    public string? CustomerGstin { get; set; }
    public string? CustomerStateCode { get; set; }
    public List<BillEditLine> Lines { get; set; } = new();
    public List<BillDraftPayment> Payments { get; set; } = new();
    public string? Notes { get; set; }
    public string? Reason { get; set; }
}

public interface IBillHistoryService
{
    /// <summary>
    /// Completed bills matching the filter, newest first. Cancelled (deleted) bills never appear
    /// here — pass <paramref name="deletedOnly"/> to see the restricted audit list instead.
    /// </summary>
    Task<IReadOnlyList<BillHistoryRow>> SearchAsync(
        int companyId, BillHistoryFilter filter, bool deletedOnly = false,
        CancellationToken ct = default);

    /// <summary>The full bill — lines and payments included — for the read-only detail view.</summary>
    Task<SalesInvoice?> GetDetailAsync(int companyId, long invoiceId, CancellationToken ct = default);

    /// <summary>
    /// Loads all completed invoices for a particular calendar day (ordered by invoice number),
    /// with lines and payments loaded for batch PDF export / soft-copy sending.
    /// </summary>
    Task<IReadOnlyList<SalesInvoice>> GetDayInvoicesAsync(int companyId, DateOnly date, CancellationToken ct = default);

    /// <summary>
    /// Recomputes a completed bill from new lines/customer/payments. Reverses the original stock
    /// and customer-balance impact first, then reapplies the new one, so a half-applied edit can
    /// never leave stock or a ledger out of step with what the bill now says. Restricted to
    /// Owner/Admin — enforced here, not just by hiding the button.
    /// </summary>
    Task<SalesInvoice> EditAsync(
        int companyId, long invoiceId, BillEditRequest request,
        int? editedByUserId, UserRole actingRole, CancellationToken ct = default);

    /// <summary>
    /// Soft-deletes a completed bill: stock and any customer balance it created are reversed, the
    /// bill is marked Cancelled and vanishes from normal history, but every original figure stays
    /// on the row for the restricted Deleted Bill Audit view. Nothing is ever physically erased.
    /// Restricted to Owner/Admin — enforced here, not just by hiding the button.
    /// </summary>
    Task DeleteAsync(
        int companyId, long invoiceId, int? deletedByUserId, UserRole actingRole, string reason,
        CancellationToken ct = default);
}

public class BillHistoryService : IBillHistoryService
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly IStockService _stock;

    public BillHistoryService(IDbContextFactory<AppDbContext> dbFactory, IStockService stock)
    {
        _dbFactory = dbFactory;
        _stock = stock;
    }

    private static void RequireOwnerOrAdmin(UserRole role)
    {
        if (role is not (UserRole.Owner or UserRole.Admin))
            throw new UnauthorizedAccessException(
                "Only an Owner or Admin can edit or delete a completed bill.");
    }

    public async Task<IReadOnlyList<BillHistoryRow>> SearchAsync(
        int companyId, BillHistoryFilter filter, bool deletedOnly = false,
        CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var query = db.SalesInvoices
            .AsNoTracking()
            .Where(i => i.CompanyId == companyId
                        && i.Status == (deletedOnly ? InvoiceStatus.Cancelled : InvoiceStatus.Completed));

        if (filter.From is DateOnly from)
        {
            var startUtc = from.ToDateTime(TimeOnly.MinValue).ToUniversalTime();
            query = query.Where(i => i.InvoiceDateUtc >= startUtc);
        }

        if (filter.To is DateOnly to)
        {
            var endUtc = to.AddDays(1).ToDateTime(TimeOnly.MinValue).ToUniversalTime();
            query = query.Where(i => i.InvoiceDateUtc < endUtc);
        }

        var text = filter.SearchText?.Trim();
        if (!string.IsNullOrEmpty(text))
        {
            query = query.Where(i =>
                i.InvoiceNumber.Contains(text)
                || i.CustomerName.Contains(text)
                || (i.CustomerMobile != null && i.CustomerMobile.Contains(text))
                || i.Lines.Any(l => l.ProductName.Contains(text)));
        }

        // SQLite's provider cannot translate a nested-collection projection (Payments.Select(...)
        // inside the outer Select), so the payment modes are read via Include and summarised in
        // memory instead of in the SQL projection.
        var invoices = await query
            .Include(i => i.Lines)
            .Include(i => i.Payments)
            .AsSplitQuery()
            .OrderByDescending(i => i.InvoiceDateUtc)
            .Take(300)
            .ToListAsync(ct);

        return invoices.Select(i => new BillHistoryRow(
            i.Id, i.InvoiceNumber, i.InvoiceDateUtc, i.CustomerName, i.CustomerMobile,
            i.Lines.Count, i.GrandTotal, i.BalanceAmount,
            PaymentSummary(i.Payments.Select(p => p.Mode).Distinct().ToList(), i.BalanceAmount, i.GrandTotal),
            i.Status)).ToList();
    }

    /// <summary>
    /// "Cash", "UPI", "Split" for more than one mode, "Credit" when nothing at all was collected,
    /// or "Part Credit" when some tender came in but the bill still carries a balance.
    /// </summary>
    private static string PaymentSummary(List<PaymentMode> modes, decimal balance, decimal grandTotal)
    {
        if (modes.Count == 0) return balance >= grandTotal ? "Credit" : "Credit";
        if (modes.Count > 1) return balance > 0m ? "Split · Part Credit" : "Split";

        var mode = modes[0] switch
        {
            PaymentMode.Cash => "Cash",
            PaymentMode.Upi => "UPI",
            PaymentMode.Card => "Card",
            PaymentMode.BankTransfer => "Bank Transfer",
            PaymentMode.Cheque => "Cheque",
            PaymentMode.Credit => "Credit",
            _ => modes[0].ToString(),
        };
        return balance > 0m ? $"{mode} · Part Credit" : mode;
    }

    public async Task<SalesInvoice?> GetDetailAsync(
        int companyId, long invoiceId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        return await db.SalesInvoices
            .AsNoTracking()
            .Include(i => i.Lines)
            .Include(i => i.Payments)
            .FirstOrDefaultAsync(i => i.CompanyId == companyId && i.Id == invoiceId, ct);
    }

    public async Task<IReadOnlyList<SalesInvoice>> GetDayInvoicesAsync(
        int companyId, DateOnly date, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var startUtc = date.ToDateTime(TimeOnly.MinValue).ToUniversalTime();
        var endUtc = date.AddDays(1).ToDateTime(TimeOnly.MinValue).ToUniversalTime();

        return await db.SalesInvoices
            .AsNoTracking()
            .Where(i => i.CompanyId == companyId
                        && i.Status == InvoiceStatus.Completed
                        && i.InvoiceDateUtc >= startUtc
                        && i.InvoiceDateUtc < endUtc)
            .Include(i => i.Lines)
            .Include(i => i.Payments)
            .AsSplitQuery()
            .OrderBy(i => i.InvoiceNumber)
            .ToListAsync(ct);
    }

    public async Task<SalesInvoice> EditAsync(
        int companyId, long invoiceId, BillEditRequest request,
        int? editedByUserId, UserRole actingRole, CancellationToken ct = default)
    {
        RequireOwnerOrAdmin(actingRole);

        if (request.Lines.Count == 0)
            throw new InvalidOperationException("A bill cannot be edited down to no items — delete it instead.");

        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var invoice = await db.SalesInvoices
            .Include(i => i.Lines)
            .Include(i => i.Payments)
            .FirstOrDefaultAsync(i => i.CompanyId == companyId && i.Id == invoiceId, ct);

        if (invoice is null)
            throw new InvalidOperationException("That bill no longer exists.");
        if (invoice.Status != InvoiceStatus.Completed)
            throw new InvalidOperationException("Only a completed bill can be edited.");

        // Snapshot before anything changes, for the audit trail and for reversing stock/balance.
        var before = $"{invoice.ItemSummary()}, total {invoice.GrandTotal:N2}, " +
                     $"customer {invoice.CustomerName}, balance {invoice.BalanceAmount:N2}";
        var oldCustomerId = invoice.CustomerId;
        var oldBalance = invoice.BalanceAmount;
        var warehouseId = invoice.WarehouseId;

        // Undo the stock the original lines took out, one movement per line exactly as it was
        // sold — never a single net adjustment, so the ledger still reads as a real trail.
        foreach (var line in invoice.Lines.Where(l => l.ProductId is not null))
        {
            await _stock.ApplyMovementAsync(db, new StockMovement
            {
                CompanyId = companyId,
                ProductId = line.ProductId!.Value,
                WarehouseId = warehouseId,
                BatchId = line.BatchId,
                Type = StockMovementType.Adjustment,
                QuantityChange = line.Quantity,
                UnitCost = line.CostPrice,
                ReferenceType = "SalesInvoiceEdit",
                ReferenceId = invoice.Id,
                ReferenceNumber = invoice.InvoiceNumber,
                PartyId = oldCustomerId,
                UserId = editedByUserId,
                Notes = "Reversed for bill edit",
            }, ct);
        }

        // Back out whatever the original bill left on the old customer's account before the new
        // figure is applied — including when the customer on the bill has changed entirely.
        if (oldCustomerId is int oldCid && oldBalance != 0m)
        {
            var oldCustomer = await db.Parties
                .FirstOrDefaultAsync(p => p.Id == oldCid && p.CompanyId == companyId, ct);
            if (oldCustomer is not null) oldCustomer.OutstandingBalance -= oldBalance;
        }

        var company = await db.Companies.FirstOrDefaultAsync(c => c.Id == companyId, ct);

        var draft = new BillDraft
        {
            CompanyId = companyId,
            WarehouseId = warehouseId,
            UserId = invoice.UserId,
            CustomerId = request.CustomerId,
            CustomerName = request.CustomerName,
            CustomerMobile = request.CustomerMobile,
            CustomerGstin = request.CustomerGstin,
            CustomerStateCode = request.CustomerStateCode,
            PriceTier = invoice.PriceTier,
            IsIntraState = invoice.IsIntraState,
            // Whether tax applies is a company-wide setting, so an edit taxes the bill exactly
            // as a fresh sale would today rather than trying to guess the original intent from
            // rates that may legitimately have been zero (an exempt item on a taxed bill).
            ApplyGst = company?.IsGstEnabled ?? true,
            Notes = request.Notes,
            // An edit changes what is on the bill, never which language it was handed over in.
            PrintLanguageCode = invoice.PrintLanguageCode,
            Lines = request.Lines.Select(l => new BillDraftLine
            {
                ProductId = l.ProductId,
                BatchId = l.BatchId,
                IsQuickSale = l.IsQuickSale,
                Origin = l.Origin,
                ProductName = l.ProductName,
                ProductNameHindi = l.ProductNameHindi,
                ProductNameTamil = l.ProductNameTamil,
                HsnCode = l.HsnCode,
                UomCode = l.UomCode,
                Quantity = l.Quantity,
                UnitPrice = l.UnitPrice,
                Mrp = l.Mrp,
                CostPrice = l.CostPrice,
                DiscountType = l.DiscountType,
                DiscountValue = l.DiscountValue,
                GstRate = l.GstRate,
                CessRate = l.CessRate,
                IsPriceInclusiveOfTax = l.IsPriceInclusiveOfTax,
            }).ToList(),
            Payments = request.Payments,
        };

        BillingService.ApplyDraft(invoice, draft);

        // Reapply stock for the new lines exactly as a fresh sale would.
        foreach (var line in invoice.Lines.Where(l => l.ProductId is not null))
        {
            await _stock.ApplyMovementAsync(db, new StockMovement
            {
                CompanyId = companyId,
                ProductId = line.ProductId!.Value,
                WarehouseId = warehouseId,
                BatchId = line.BatchId,
                Type = StockMovementType.Sale,
                QuantityChange = -line.Quantity,
                UnitCost = line.CostPrice,
                ReferenceType = nameof(SalesInvoice),
                ReferenceId = invoice.Id,
                ReferenceNumber = invoice.InvoiceNumber,
                PartyId = request.CustomerId,
                UserId = editedByUserId,
                Notes = "Reapplied after bill edit",
            }, ct);
        }

        if (request.CustomerId is int newCid && invoice.BalanceAmount != 0m)
        {
            var newCustomer = await db.Parties
                .FirstOrDefaultAsync(p => p.Id == newCid && p.CompanyId == companyId, ct);
            if (newCustomer is not null) newCustomer.OutstandingBalance += invoice.BalanceAmount;
        }

        var after = $"{invoice.ItemSummary()}, total {invoice.GrandTotal:N2}, " +
                    $"customer {invoice.CustomerName}, balance {invoice.BalanceAmount:N2}";

        db.AuditLogs.Add(new AuditLog
        {
            CompanyId = companyId,
            UserId = editedByUserId,
            Action = "BillEdited",
            EntityType = nameof(SalesInvoice),
            EntityId = invoice.Id.ToString(),
            Details = $"{invoice.InvoiceNumber} — before: {before} | after: {after}" +
                      (string.IsNullOrWhiteSpace(request.Reason) ? "" : $" | reason: {request.Reason}"),
        });

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return invoice;
    }

    public async Task DeleteAsync(
        int companyId, long invoiceId, int? deletedByUserId, UserRole actingRole, string reason,
        CancellationToken ct = default)
    {
        RequireOwnerOrAdmin(actingRole);

        if (string.IsNullOrWhiteSpace(reason))
            throw new InvalidOperationException("A reason is required to delete a bill.");

        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var invoice = await db.SalesInvoices
            .Include(i => i.Lines)
            .Include(i => i.Payments)
            .FirstOrDefaultAsync(i => i.CompanyId == companyId && i.Id == invoiceId, ct);

        if (invoice is null)
            throw new InvalidOperationException("That bill no longer exists.");
        if (invoice.Status != InvoiceStatus.Completed)
            throw new InvalidOperationException("That bill has already been deleted.");

        // Full snapshot for the protected audit record — nothing here is ever physically erased;
        // the invoice, its lines and its payments all stay exactly as they were.
        var snapshot = $"{invoice.ItemSummary()}, total {invoice.GrandTotal:N2}, " +
                       $"customer {invoice.CustomerName}, payment " +
                       $"{string.Join("+", invoice.Payments.Select(p => $"{p.Mode} {p.Amount:N2}"))}, " +
                       $"balance {invoice.BalanceAmount:N2}";

        foreach (var line in invoice.Lines.Where(l => l.ProductId is not null))
        {
            await _stock.ApplyMovementAsync(db, new StockMovement
            {
                CompanyId = companyId,
                ProductId = line.ProductId!.Value,
                WarehouseId = invoice.WarehouseId,
                BatchId = line.BatchId,
                Type = StockMovementType.Adjustment,
                QuantityChange = line.Quantity,
                UnitCost = line.CostPrice,
                ReferenceType = "SalesInvoiceDelete",
                ReferenceId = invoice.Id,
                ReferenceNumber = invoice.InvoiceNumber,
                PartyId = invoice.CustomerId,
                UserId = deletedByUserId,
                Notes = $"Reversed for bill deletion: {reason}",
            }, ct);
        }

        if (invoice.CustomerId is int customerId && invoice.BalanceAmount != 0m)
        {
            var customer = await db.Parties
                .FirstOrDefaultAsync(p => p.Id == customerId && p.CompanyId == companyId, ct);
            if (customer is not null) customer.OutstandingBalance -= invoice.BalanceAmount;
        }

        invoice.Status = InvoiceStatus.Cancelled;

        db.AuditLogs.Add(new AuditLog
        {
            CompanyId = companyId,
            UserId = deletedByUserId,
            Action = "BillDeleted",
            EntityType = nameof(SalesInvoice),
            EntityId = invoice.Id.ToString(),
            Details = $"{invoice.InvoiceNumber} — {snapshot} | reason: {reason}",
        });

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }
}

internal static class SalesInvoiceHistoryExtensions
{
    public static string ItemSummary(this SalesInvoice invoice) =>
        $"{invoice.Lines.Count} item(s)";
}
