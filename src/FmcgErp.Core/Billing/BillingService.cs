using FmcgErp.Core.Inventory;
using FmcgErp.Data;
using FmcgErp.Domain;
using Microsoft.EntityFrameworkCore;

namespace FmcgErp.Core.Billing;

public interface IBillingService
{
    Task<SalesInvoice> SaveAsync(BillDraft draft, CancellationToken ct = default);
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

        var totals = InvoiceCalculator.Compute(
            draft.Lines, draft.BillDiscountAmount, draft.IsIntraState, draft.ApplyGst);

        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var invoiceDate = draft.InvoiceDateUtc ?? DateTime.UtcNow;
        var invoiceNumber = await _numbers.NextAsync(db, draft.CompanyId, "SalesInvoice", invoiceDate, ct);

        var paid = Money.Round(draft.Payments.Sum(p => p.Amount));

        var invoice = new SalesInvoice
        {
            CompanyId = draft.CompanyId,
            InvoiceNumber = invoiceNumber,
            InvoiceDateUtc = invoiceDate,
            FinancialYear = FinancialYear.For(invoiceDate),
            CustomerId = draft.CustomerId,
            CustomerName = draft.CustomerName,
            CustomerMobile = draft.CustomerMobile,
            CustomerGstin = draft.CustomerGstin,
            CustomerStateCode = draft.CustomerStateCode,
            PriceTier = draft.PriceTier,
            WarehouseId = draft.WarehouseId,
            IsIntraState = draft.IsIntraState,
            GrossAmount = totals.Gross,
            LineDiscountTotal = totals.LineDiscountTotal,
            BillDiscountAmount = totals.BillDiscountAmount,
            TaxableAmount = totals.Taxable,
            CgstAmount = totals.Cgst,
            SgstAmount = totals.Sgst,
            IgstAmount = totals.Igst,
            CessAmount = totals.Cess,
            RoundOff = totals.RoundOff,
            GrandTotal = totals.GrandTotal,
            PaidAmount = paid,
            BalanceAmount = totals.GrandTotal - paid,
            Status = InvoiceStatus.Completed,
            Notes = draft.Notes,
            UserId = draft.UserId,
        };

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

        foreach (var p in draft.Payments.Where(p => p.Amount != 0m))
        {
            invoice.Payments.Add(new SalesPayment
            {
                Mode = p.Mode,
                Amount = p.Amount,
                ReferenceNumber = p.ReferenceNumber,
            });
        }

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
            var customer = await db.Parties.FirstOrDefaultAsync(p => p.Id == customerId, ct);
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
}
