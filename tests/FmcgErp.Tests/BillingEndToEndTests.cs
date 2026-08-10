// Explicit: enabling UseWPF drops System.IO from the SDK's implicit usings, because
// System.IO.Path would collide with System.Windows.Shapes.Path.
using System.IO;
using FmcgErp.Core.Billing;
using FmcgErp.Core.Catalog;
using FmcgErp.Core.Inventory;
using FmcgErp.Core.Setup;
using FmcgErp.Data;
using FmcgErp.Domain;
using FmcgErp.Printing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FmcgErp.Tests;

/// <summary>
/// Drives a real bill through the real services against a real SQLite file: migrate, seed, scan a
/// barcode, save the invoice, then check the money, the stock and the printed output.
/// </summary>
public class BillingEndToEndTests : IAsyncLifetime
{
    private string _dbFile = "";
    private ServiceProvider _services = null!;

    private const string LaysBarcode = "8901234500059"; // Lays Cream & Onion 52g, MRP 20, GST 5%
    private const string FarsanBarcode = "8901234500264"; // Loose Sev, 260/kg

    public async Task InitializeAsync()
    {
        _dbFile = Path.Combine(Path.GetTempPath(), $"fmcgerp-test-{Guid.NewGuid():N}.db");

        var services = new ServiceCollection();
        services.AddDbContextFactory<AppDbContext>(o =>
            o.UseSqlite(DbPaths.BuildConnectionString(_dbFile)));
        services.AddSingleton<IStockService, StockService>();
        services.AddSingleton<INumberSeriesService, NumberSeriesService>();
        services.AddSingleton<IPricingService, PricingService>();
        services.AddSingleton<IProductLookupService, ProductLookupService>();
        services.AddSingleton<IBillingService, BillingService>();
        services.AddSingleton<IDatabaseInitializer, DatabaseInitializer>();
        services.AddSingleton<IInvoicePdfService, InvoicePdfService>();

        _services = services.BuildServiceProvider();
        await _services.GetRequiredService<IDatabaseInitializer>().InitializeAsync();
    }

    public async Task DisposeAsync()
    {
        await _services.DisposeAsync();

        // SQLite keeps the handle briefly after dispose; a failed delete must not fail the run.
        try { File.Delete(_dbFile); } catch (IOException) { }
    }

    private IDbContextFactory<AppDbContext> Factory =>
        _services.GetRequiredService<IDbContextFactory<AppDbContext>>();

    private async Task<(int CompanyId, int WarehouseId)> ContextIdsAsync()
    {
        await using var db = await Factory.CreateDbContextAsync();
        var company = await db.Companies.FirstAsync();
        var warehouse = await db.Warehouses.FirstAsync();
        return (company.Id, warehouse.Id);
    }

    [Fact]
    public async Task SeedingCreatesAUsableCatalogue()
    {
        await using var db = await Factory.CreateDbContextAsync();

        Assert.True(await db.Companies.AnyAsync());
        Assert.True(await db.Products.CountAsync() >= 20);
        Assert.True(await db.Uoms.AnyAsync(u => u.Code == "KG"));
        Assert.True(await db.Users.AnyAsync(u => u.Username == "admin"));

        // Every seeded product must have opening stock, or the first bill fails on day one.
        Assert.True(await db.StockLevels.CountAsync() >= 20);
    }

    [Fact]
    public async Task ScanningABarcodeReturnsThePriceAndStock()
    {
        var (companyId, warehouseId) = await ContextIdsAsync();
        var lookup = _services.GetRequiredService<IProductLookupService>();

        var product = await lookup.FindByBarcodeAsync(companyId, warehouseId, LaysBarcode);

        Assert.NotNull(product);
        Assert.Equal("Lays American Style Cream Onion 52g", product!.Name);
        Assert.Equal(20m, product.Mrp);
        Assert.Equal(5m, product.GstRate);
        Assert.Equal(100m, product.StockOnHand);
    }

    [Fact]
    public async Task TypeAheadFindsProductsByPartialName()
    {
        var (companyId, warehouseId) = await ContextIdsAsync();
        var lookup = _services.GetRequiredService<IProductLookupService>();

        var results = await lookup.SearchAsync(companyId, warehouseId, "lays");

        Assert.NotEmpty(results);
        Assert.All(results, r => Assert.Contains("Lays", r.Name, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task SavingABillWritesTheInvoiceAndDeductsStock()
    {
        var (companyId, warehouseId) = await ContextIdsAsync();
        var lookup = _services.GetRequiredService<IProductLookupService>();
        var billing = _services.GetRequiredService<IBillingService>();

        var product = (await lookup.FindByBarcodeAsync(companyId, warehouseId, LaysBarcode))!;

        var invoice = await billing.SaveAsync(new BillDraft
        {
            CompanyId = companyId,
            WarehouseId = warehouseId,
            CustomerName = "Walk-in",
            Lines =
            {
                new BillDraftLine
                {
                    ProductId = product.Id,
                    ProductName = product.Name,
                    HsnCode = product.HsnCode,
                    UomCode = product.UomCode,
                    Quantity = 3m,
                    UnitPrice = product.Mrp,
                    Mrp = product.Mrp,
                    CostPrice = product.PurchasePrice,
                    GstRate = product.GstRate,
                    IsPriceInclusiveOfTax = true,
                },
            },
            Payments = { new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 60m } },
        });

        Assert.StartsWith("INV/", invoice.InvoiceNumber);
        Assert.EndsWith("/00001", invoice.InvoiceNumber);
        Assert.Equal(60m, invoice.GrandTotal);
        Assert.Equal(0m, invoice.BalanceAmount);

        // Tax is derived from the line total, not per unit: 60 / 1.05 = 57.14 taxable + 2.86 GST.
        // Rounding each unit first (19.05 x 3 = 57.15) would total 60.01 and break the MRP.
        Assert.Equal(57.14m, invoice.TaxableAmount);
        Assert.Equal(1.43m, invoice.CgstAmount);
        Assert.Equal(1.43m, invoice.SgstAmount);
        Assert.Equal(0m, invoice.IgstAmount);
        Assert.Equal(invoice.GrandTotal,
            invoice.TaxableAmount + invoice.CgstAmount + invoice.SgstAmount);

        await using var db = await Factory.CreateDbContextAsync();

        var onHand = await db.StockLevels
            .Where(s => s.ProductId == product.Id)
            .SumAsync(s => s.Quantity);
        Assert.Equal(97m, onHand);

        var ledger = await db.StockLedgers
            .SingleAsync(l => l.ReferenceId == invoice.Id
                              && l.MovementType == StockMovementType.Sale);
        Assert.Equal(-3m, ledger.QuantityChange);
        Assert.Equal(97m, ledger.BalanceAfter);
        Assert.Equal(invoice.InvoiceNumber, ledger.ReferenceNumber);
    }

    [Fact]
    public async Task InvoiceNumbersIncrementWithoutGaps()
    {
        var (companyId, warehouseId) = await ContextIdsAsync();
        var lookup = _services.GetRequiredService<IProductLookupService>();
        var billing = _services.GetRequiredService<IBillingService>();
        var product = (await lookup.FindByBarcodeAsync(companyId, warehouseId, LaysBarcode))!;

        var numbers = new List<string>();
        for (var i = 0; i < 3; i++)
        {
            var invoice = await billing.SaveAsync(NewDraft(companyId, warehouseId, product, 1m));
            numbers.Add(invoice.InvoiceNumber);
        }

        Assert.Equal(3, numbers.Distinct().Count());
        Assert.EndsWith("/00001", numbers[0]);
        Assert.EndsWith("/00002", numbers[1]);
        Assert.EndsWith("/00003", numbers[2]);
    }

    [Fact]
    public async Task CreditSaleRaisesTheCustomerOutstanding()
    {
        var (companyId, warehouseId) = await ContextIdsAsync();
        var lookup = _services.GetRequiredService<IProductLookupService>();
        var billing = _services.GetRequiredService<IBillingService>();
        var product = (await lookup.FindByBarcodeAsync(companyId, warehouseId, LaysBarcode))!;

        await using (var setup = await Factory.CreateDbContextAsync())
        {
            var customer = await setup.Parties.FirstAsync(p => p.Type == PartyType.Customer);
            Assert.Equal(0m, customer.OutstandingBalance);
        }

        await using var db = await Factory.CreateDbContextAsync();
        var shop = await db.Parties.FirstAsync(p => p.Type == PartyType.Customer);

        var draft = NewDraft(companyId, warehouseId, product, 5m);
        draft.CustomerId = shop.Id;
        draft.CustomerName = shop.Name;
        // Half paid in cash, the rest on the ledger.
        draft.Payments = [new BillDraftPayment { Mode = PaymentMode.Cash, Amount = 40m }];

        var invoice = await billing.SaveAsync(draft);

        Assert.Equal(100m, invoice.GrandTotal);
        Assert.Equal(60m, invoice.BalanceAmount);

        await using var check = await Factory.CreateDbContextAsync();
        var updated = await check.Parties.FirstAsync(p => p.Id == shop.Id);
        Assert.Equal(60m, updated.OutstandingBalance);
    }

    [Fact]
    public async Task LooseFarsanBillsByFractionalWeight()
    {
        var (companyId, warehouseId) = await ContextIdsAsync();
        var lookup = _services.GetRequiredService<IProductLookupService>();
        var billing = _services.GetRequiredService<IBillingService>();

        var sev = (await lookup.FindByBarcodeAsync(companyId, warehouseId, FarsanBarcode))!;
        Assert.True(sev.IsWeighed);
        Assert.Equal("KG", sev.UomCode);

        // 250 grams at 260/kg.
        var invoice = await billing.SaveAsync(NewDraft(companyId, warehouseId, sev, 0.25m));

        Assert.Equal(65m, invoice.GrandTotal);

        await using var db = await Factory.CreateDbContextAsync();
        var onHand = await db.StockLevels.Where(s => s.ProductId == sev.Id).SumAsync(s => s.Quantity);
        Assert.Equal(24.75m, onHand);
    }

    [Fact]
    public async Task NewCompaniesStartWithGstTurnedOff()
    {
        await using var db = await Factory.CreateDbContextAsync();
        var company = await db.Companies.FirstAsync();

        Assert.False(company.IsGstEnabled);
    }

    [Fact]
    public async Task GstDisabledBillChargesNoTaxAndStoresNoRate()
    {
        var (companyId, warehouseId) = await ContextIdsAsync();
        var lookup = _services.GetRequiredService<IProductLookupService>();
        var billing = _services.GetRequiredService<IBillingService>();

        var product = (await lookup.FindByBarcodeAsync(companyId, warehouseId, LaysBarcode))!;
        // The product still carries a 5% rate; the bill must ignore it.
        Assert.Equal(5m, product.GstRate);

        var draft = NewDraft(companyId, warehouseId, product, 3m);
        draft.ApplyGst = false;

        var invoice = await billing.SaveAsync(draft);

        Assert.Equal(60m, invoice.GrandTotal);
        Assert.Equal(60m, invoice.TaxableAmount);
        Assert.Equal(0m, invoice.CgstAmount);
        Assert.Equal(0m, invoice.SgstAmount);
        Assert.Equal(0m, invoice.IgstAmount);
        Assert.Equal(0m, invoice.CessAmount);

        await using var db = await Factory.CreateDbContextAsync();
        var line = await db.SalesInvoiceLines.FirstAsync(l => l.SalesInvoiceId == invoice.Id);

        Assert.Equal(0m, line.GstRate);
        Assert.Equal(0m, line.CgstAmount);
        Assert.Equal(60m, line.TaxableAmount);
        Assert.Equal(60m, line.LineTotal);

        // Stock must still move exactly as it does on a taxed bill.
        var onHand = await db.StockLevels
            .Where(s => s.ProductId == product.Id)
            .SumAsync(s => s.Quantity);
        Assert.Equal(97m, onHand);
    }

    [Fact]
    public async Task GstDisabledBillStillPrints()
    {
        var (companyId, warehouseId) = await ContextIdsAsync();
        var lookup = _services.GetRequiredService<IProductLookupService>();
        var billing = _services.GetRequiredService<IBillingService>();
        var pdf = _services.GetRequiredService<IInvoicePdfService>();

        var product = (await lookup.FindByBarcodeAsync(companyId, warehouseId, LaysBarcode))!;
        var draft = NewDraft(companyId, warehouseId, product, 2m);
        draft.ApplyGst = false;
        var invoice = await billing.SaveAsync(draft);

        await using var db = await Factory.CreateDbContextAsync();
        var company = await db.Companies.FirstAsync();
        var saved = await db.SalesInvoices
            .Include(i => i.Lines)
            .Include(i => i.Payments)
            .FirstAsync(i => i.Id == invoice.Id);

        Assert.False(company.IsGstEnabled);

        var pdfBytes = pdf.Render(company, saved);
        Assert.True(pdfBytes.Length > 1000);

        var receipt = ThermalReceiptBuilder.Build(
            company, saved, ThermalPaper.Mm80, openCashDrawer: false);
        var text = System.Text.Encoding.GetEncoding(437).GetString(receipt);

        // No tax lines should appear anywhere on a tax-free receipt.
        Assert.DoesNotContain("CGST", text);
        Assert.DoesNotContain("SGST", text);
        Assert.Contains("TOTAL", text);

        // Leave a sample of the non-GST layout next to the GST one for visual comparison.
        var dir = Path.Combine(Path.GetTempPath(), "fmcgerp-samples-nogst");
        Directory.CreateDirectory(dir);
        var previews = pdf.RenderPreviewImages(company, saved);
        for (var i = 0; i < previews.Count; i++)
            File.WriteAllBytes(Path.Combine(dir, $"preview-{i + 1}.png"), previews[i]);
    }

    [Fact]
    public async Task AnEmptyBillIsRejected()
    {
        var (companyId, warehouseId) = await ContextIdsAsync();
        var billing = _services.GetRequiredService<IBillingService>();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            billing.SaveAsync(new BillDraft { CompanyId = companyId, WarehouseId = warehouseId }));
    }

    [Fact]
    public async Task SavedInvoiceRendersToPdfAndThermalBytes()
    {
        var (companyId, warehouseId) = await ContextIdsAsync();
        var lookup = _services.GetRequiredService<IProductLookupService>();
        var billing = _services.GetRequiredService<IBillingService>();
        var pdf = _services.GetRequiredService<IInvoicePdfService>();

        var product = (await lookup.FindByBarcodeAsync(companyId, warehouseId, LaysBarcode))!;
        var invoice = await billing.SaveAsync(NewDraft(companyId, warehouseId, product, 2m));

        await using var db = await Factory.CreateDbContextAsync();
        var company = await db.Companies.FirstAsync();
        var saved = await db.SalesInvoices
            .Include(i => i.Lines)
            .Include(i => i.Payments)
            .FirstAsync(i => i.Id == invoice.Id);

        var pdfBytes = pdf.Render(company, saved);
        Assert.True(pdfBytes.Length > 1000);
        Assert.Equal(0x25, pdfBytes[0]); // '%' — the PDF magic number "%PDF"

        // Also exercise the on-disk path, and leave a sample behind so the printed layout can be
        // eyeballed after a change to the invoice template.
        var sampleDir = Path.Combine(Path.GetTempPath(), "fmcgerp-samples");
        var savedPath = pdf.SaveToFile(company, saved, sampleDir);
        Assert.True(File.Exists(savedPath));
        Assert.DoesNotContain('/', Path.GetFileName(savedPath));

        var previews = pdf.RenderPreviewImages(company, saved);
        Assert.NotEmpty(previews);
        for (var i = 0; i < previews.Count; i++)
            File.WriteAllBytes(Path.Combine(sampleDir, $"preview-{i + 1}.png"), previews[i]);

        foreach (var paper in new[] { ThermalPaper.Mm58, ThermalPaper.Mm80 })
        {
            var receipt = ThermalReceiptBuilder.Build(company, saved, paper, openCashDrawer: true);
            Assert.True(receipt.Length > 200);

            // The header is uppercased and wrapped for double-width printing, and the bill
            // number is shortened to its running part, so match on those.
            var text = System.Text.Encoding.GetEncoding(437).GetString(receipt);
            Assert.Contains("MY FMCG", text);
            Assert.Contains("Bill No: 1", text);
            Assert.Contains("TOTAL", text);
        }
    }

    [Fact]
    public void AmountInWordsReadsTheIndianWay()
    {
        Assert.Equal("Rupees One Hundred Only", NumberToWords.Rupees(100m));
        Assert.Equal("Rupees One Thousand Two Hundred Fifty Only", NumberToWords.Rupees(1250m));
        Assert.Equal("Rupees One Lakh Only", NumberToWords.Rupees(100000m));
        Assert.Equal("Rupees One Crore Only", NumberToWords.Rupees(10000000m));
        Assert.Equal("Rupees Sixty and Fifty Paise Only", NumberToWords.Rupees(60.50m));
    }

    private static BillDraft NewDraft(
        int companyId, int warehouseId, ProductLookup product, decimal quantity) => new()
    {
        CompanyId = companyId,
        WarehouseId = warehouseId,
        CustomerName = "Walk-in",
        Lines =
        {
            new BillDraftLine
            {
                ProductId = product.Id,
                ProductName = product.Name,
                HsnCode = product.HsnCode,
                UomCode = product.UomCode,
                Quantity = quantity,
                UnitPrice = product.Mrp,
                Mrp = product.Mrp,
                CostPrice = product.PurchasePrice,
                GstRate = product.GstRate,
                IsPriceInclusiveOfTax = true,
            },
        },
    };
}
