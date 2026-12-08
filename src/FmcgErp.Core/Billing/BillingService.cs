using FmcgErp.Core.Inventory;
using FmcgErp.Data;
using FmcgErp.Domain;
using Microsoft.EntityFrameworkCore;

namespace FmcgErp.Core.Billing;

public interface IBillingService
{
    Task<SalesInvoice> SaveAsync(BillDraft draft, CancellationToken ct = default);

    /// <summary>
    /// The same header, lines and totals a save would produce, but never touching the database
    /// or reserving an invoice number — for a receipt preview or a pre-save print while the
    /// cashier is still deciding whether to commit the bill.
    /// </summary>
    SalesInvoice BuildPreview(BillDraft draft);
}

public class BillingService : IBillingService
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly INumberSeriesService _numbers;
    private readonly IStockService _stock;

    public BillingService(
        IDbContextFactory<AppDbContext> dbFactory,
        INumberSeriesService numbers,
        IStockService stock)
    {
        _dbFactory = dbFactory;
        _numbers = numbers;
        _stock = stock;
    }

    /// <summary>
    /// Persists a bill: header, lines, tenders, stock ledger and the customer's running balance
    /// all commit in a single transaction, so a bill can never exist without its stock movements.
    /// </summary>
    public async Task<SalesInvoice> SaveAsync(BillDraft draft, CancellationToken ct = default)
    {
        if (draft.Lines.Count == 0)
            throw new InvalidOperationException("Cannot save a bill with no items.");

        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var invoiceDate = draft.InvoiceDateUtc ?? DateTime.UtcNow;
        var invoiceNumber = await _numbers.NextAsync(db, draft.CompanyId, "SalesInvoice", invoiceDate, ct);

        var invoice = new SalesInvoice
        {
            InvoiceNumber = invoiceNumber,
            InvoiceDateUtc = invoiceDate,
            FinancialYear = FinancialYear.For(invoiceDate),
        };
        ApplyDraft(invoice, draft);

        db.SalesInvoices.Add(invoice);
        await db.SaveChangesAsync(ct);

        // Quick Sale lines have no product to move, so they are simply skipped. Stock is a
        // convenience here, never a gate on billing.
        foreach (var line in invoice.Lines.Where(l => l.ProductId is not null))
        {
            await _stock.ApplyMovementAsync(db, new StockMovement
            {
                CompanyId = draft.CompanyId,
                ProductId = line.ProductId!.Value,
                WarehouseId = draft.WarehouseId,
                BatchId = line.BatchId,
                Type = StockMovementType.Sale,
                QuantityChange = -line.Quantity,
                UnitCost = line.CostPrice,
                ReferenceType = nameof(SalesInvoice),
                ReferenceId = invoice.Id,
                ReferenceNumber = invoice.InvoiceNumber,
                PartyId = draft.CustomerId,
                UserId = draft.UserId,
                MovedAtUtc = invoiceDate,
            }, ct);
        }

        if (draft.CustomerId is int customerId && invoice.BalanceAmount != 0m)
        {
            var customer = await db.Parties
                .FirstOrDefaultAsync(p => p.Id == customerId && p.CompanyId == draft.CompanyId, ct);
            if (customer is not null)
            {
                customer.OutstandingBalance += invoice.BalanceAmount;

                // Credit is a financial event in its own right: this is the moment the shop
                // started being owed the money, and the audit history has to show it.
                db.AuditLogs.Add(new AuditLog
                {
                    CompanyId = draft.CompanyId,
                    UserId = draft.UserId,
                    Action = "CreditCreated",
                    EntityType = nameof(SalesInvoice),
                    EntityId = invoice.Id.ToString(),
                    Details = $"{invoice.InvoiceNumber} left {invoice.BalanceAmount:N2} " +
                              $"on {customer.Name}'s account; balance now " +
                              $"{customer.OutstandingBalance:N2}",
                    AtUtc = invoiceDate,
                });
            }
        }

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return invoice;
    }

    /// <summary>
    /// Builds the same invoice a save would, using a placeholder number and the current instant —
    /// nothing is reserved or written, so calling this twice in a row for a changing draft is
    /// always safe.
    /// </summary>
    public SalesInvoice BuildPreview(BillDraft draft)
    {
        if (draft.Lines.Count == 0)
            throw new InvalidOperationException("Cannot preview a bill with no items.");

        var invoice = new SalesInvoice
        {
            InvoiceNumber = "PREVIEW",
            InvoiceDateUtc = draft.InvoiceDateUtc ?? DateTime.UtcNow,
            FinancialYear = FinancialYear.For(draft.InvoiceDateUtc ?? DateTime.UtcNow),
        };
        ApplyDraft(invoice, draft);
        return invoice;
    }

    /// <summary>
    /// Writes the header, lines and payments a bill is made of onto an existing invoice in
    /// place — shared by <see cref="SaveAsync"/>, <see cref="BuildPreview"/> and
    /// <see cref="BillHistoryService"/>'s edit flow so none of them can disagree on a total.
    ///
    /// Deliberately leaves <see cref="SalesInvoice.InvoiceNumber"/>,
    /// <see cref="SalesInvoice.InvoiceDateUtc"/> and <see cref="SalesInvoice.FinancialYear"/>
    /// untouched: a fresh save sets them before calling this, and an edit must never let
    /// changing a line quietly renumber or redate the original transaction.
    /// </summary>
    public static void ApplyDraft(SalesInvoice invoice, BillDraft draft)
    {
        var totals = InvoiceCalculator.Compute(
            draft.Lines, draft.BillDiscountAmount, draft.IsIntraState, draft.ApplyGst);

        var paid = Money.Round(draft.Payments.Sum(p => p.Amount));

        invoice.CompanyId = draft.CompanyId;
        invoice.CustomerId = draft.CustomerId;
        invoice.CustomerName = draft.CustomerName;
        invoice.CustomerMobile = draft.CustomerMobile;
        invoice.CustomerGstin = draft.CustomerGstin;
        invoice.CustomerStateCode = draft.CustomerStateCode;
        invoice.PriceTier = draft.PriceTier;
        invoice.WarehouseId = draft.WarehouseId;
        invoice.IsIntraState = draft.IsIntraState;
        invoice.GrossAmount = totals.Gross;
        invoice.LineDiscountTotal = totals.LineDiscountTotal;
        invoice.BillDiscountAmount = totals.BillDiscountAmount;
        invoice.TaxableAmount = totals.Taxable;
        invoice.CgstAmount = totals.Cgst;
        invoice.SgstAmount = totals.Sgst;
        invoice.IgstAmount = totals.Igst;
        invoice.CessAmount = totals.Cess;
        invoice.RoundOff = totals.RoundOff;
        invoice.GrandTotal = totals.GrandTotal;
        invoice.PaidAmount = paid;
        invoice.BalanceAmount = totals.GrandTotal - paid;
        invoice.Status = InvoiceStatus.Completed;
        invoice.Notes = draft.Notes;
        invoice.PrintLanguageCode = draft.PrintLanguageCode;
        invoice.UserId = draft.UserId;

        // Cleared rather than replaced: SalesInvoiceLine.SalesInvoiceId is a required FK, so EF
        // Core deletes the orphaned rows on save instead of leaving them stranded.
        invoice.Lines.Clear();
        for (var i = 0; i < draft.Lines.Count; i++)
        {
            var src = draft.Lines[i];
            var calc = totals.Lines[i];

            invoice.Lines.Add(new SalesInvoiceLine
            {
                LineNumber = i + 1,
                ProductId = src.ProductId,
                BatchId = src.BatchId,
                IsQuickSale = src.IsQuickSale || src.ProductId is null,
                Origin = src.Origin,
                ProductName = src.ProductName,
                ProductNameHindi = src.ProductNameHindi,
                ProductNameTamil = src.ProductNameTamil,
                HsnCode = src.HsnCode,
                UomCode = src.UomCode,
                Quantity = src.Quantity,
                UnitPrice = src.UnitPrice,
                Mrp = src.Mrp,
                IsPriceInclusiveOfTax = src.IsPriceInclusiveOfTax,
                DiscountType = src.DiscountType,
                DiscountValue = src.DiscountValue,
                // The bill-level discount is folded in here so the line's own numbers still
                // reconcile against the invoice totals when the bill is reprinted.
                DiscountAmount = calc.LineDiscount + calc.BillDiscountShare,
                // Store zero rates on a tax-free bill so a reprint years later cannot show a
                // rate next to a nil tax amount and look like a calculation error.
                GstRate = draft.ApplyGst ? src.GstRate : 0m,
                CessRate = draft.ApplyGst ? src.CessRate : 0m,
                TaxableAmount = calc.Tax.Taxable,
                CgstAmount = calc.Tax.Cgst,
                SgstAmount = calc.Tax.Sgst,
                IgstAmount = calc.Tax.Igst,
                CessAmount = calc.Tax.Cess,
                LineTotal = calc.LineTotal,
                CostPrice = src.CostPrice,
            });
        }

        invoice.Payments.Clear();
        foreach (var p in draft.Payments.Where(p => p.Amount != 0m))
        {
            invoice.Payments.Add(new SalesPayment
            {
                Mode = p.Mode,
                Amount = p.Amount,
                ReferenceNumber = p.ReferenceNumber,
            });
        }
    }
}
