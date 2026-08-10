using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using FmcgErp.Data;
using FmcgErp.Desktop.Services;
using FmcgErp.Domain;
using Microsoft.EntityFrameworkCore;

namespace FmcgErp.Desktop.ViewModels;

public sealed record TopProductRow(string Name, decimal Quantity, decimal Value);

public sealed record LowStockRow(string Name, decimal OnHand, decimal ReorderLevel);

public partial class DashboardViewModel : ObservableObject
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly ISessionService _session;

    public DashboardViewModel(IDbContextFactory<AppDbContext> dbFactory, ISessionService session)
    {
        _dbFactory = dbFactory;
        _session = session;
    }

    [ObservableProperty] private decimal _todaySales;
    [ObservableProperty] private int _todayBillCount;
    [ObservableProperty] private decimal _weekSales;
    [ObservableProperty] private decimal _monthSales;
    [ObservableProperty] private decimal _retailSales;
    [ObservableProperty] private decimal _wholesaleSales;
    [ObservableProperty] private decimal _feriwalaSales;
    [ObservableProperty] private decimal _pendingCollections;

    /// <summary>Owed by route vendors specifically — kept apart from ordinary customer credit.</summary>
    [ObservableProperty] private decimal _feriwalaOutstanding;
    [ObservableProperty] private decimal _stockValue;
    [ObservableProperty] private int _lowStockCount;
    [ObservableProperty] private bool _isBusy;

    public string TodayLabel => DateTime.Now.ToString("dddd, dd MMMM yyyy");

    public ObservableCollection<TopProductRow> TopProducts { get; } = new();
    public ObservableCollection<LowStockRow> LowStock { get; } = new();

    public async Task LoadAsync()
    {
        if (_session.CompanyId == 0) return;

        IsBusy = true;
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            var companyId = _session.CompanyId;
            var warehouseId = _session.WarehouseId;

            // Local midnight converted to UTC, because that is how the rows are stored and the
            // shopkeeper's "today" is a local-time question.
            var todayStart = DateTime.Today.ToUniversalTime();
            var weekStart = DateTime.Today.AddDays(-6).ToUniversalTime();
            var monthStart = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1)
                .ToUniversalTime();

            var completed = db.SalesInvoices
                .AsNoTracking()
                .Where(i => i.CompanyId == companyId && i.Status == InvoiceStatus.Completed);

            TodaySales = await completed.Where(i => i.InvoiceDateUtc >= todayStart)
                .SumAsync(i => (decimal?)i.GrandTotal) ?? 0m;
            TodayBillCount = await completed.CountAsync(i => i.InvoiceDateUtc >= todayStart);
            WeekSales = await completed.Where(i => i.InvoiceDateUtc >= weekStart)
                .SumAsync(i => (decimal?)i.GrandTotal) ?? 0m;
            MonthSales = await completed.Where(i => i.InvoiceDateUtc >= monthStart)
                .SumAsync(i => (decimal?)i.GrandTotal) ?? 0m;

            var monthByTier = completed.Where(i => i.InvoiceDateUtc >= monthStart);
            RetailSales = await monthByTier.Where(i => i.PriceTier == PriceTier.Retail)
                .SumAsync(i => (decimal?)i.GrandTotal) ?? 0m;
            WholesaleSales = await monthByTier.Where(i => i.PriceTier == PriceTier.Wholesale)
                .SumAsync(i => (decimal?)i.GrandTotal) ?? 0m;
            FeriwalaSales = await monthByTier.Where(i => i.PriceTier == PriceTier.Feriwala)
                .SumAsync(i => (decimal?)i.GrandTotal) ?? 0m;

            PendingCollections = await db.Parties
                .AsNoTracking()
                .Where(p => p.CompanyId == companyId && p.OutstandingBalance > 0m
                            && p.Type == PartyType.Customer)
                .SumAsync(p => (decimal?)p.OutstandingBalance) ?? 0m;

            FeriwalaOutstanding = await db.Parties
                .AsNoTracking()
                .Where(p => p.CompanyId == companyId && p.OutstandingBalance > 0m
                            && p.Type == PartyType.Feriwala)
                .SumAsync(p => (decimal?)p.OutstandingBalance) ?? 0m;

            StockValue = await db.StockLevels
                .AsNoTracking()
                .Where(s => s.CompanyId == companyId && s.Quantity > 0m)
                .SumAsync(s => (decimal?)(s.Quantity * s.Product!.PurchasePrice)) ?? 0m;

            var top = await db.SalesInvoiceLines
                .AsNoTracking()
                .Where(l => l.Invoice!.CompanyId == companyId
                            && l.Invoice.InvoiceDateUtc >= monthStart
                            && l.Invoice.Status == InvoiceStatus.Completed)
                .GroupBy(l => l.ProductName)
                // Grouped aggregates must land in an anonymous type. Projecting straight into a
                // record constructor stops EF recognising the Sum calls as SQL aggregates and it
                // abandons the whole query as untranslatable.
                .Select(g => new
                {
                    Name = g.Key,
                    Quantity = g.Sum(x => x.Quantity),
                    Value = g.Sum(x => x.LineTotal),
                })
                .OrderByDescending(r => r.Value)
                .Take(8)
                .ToListAsync();

            TopProducts.Clear();
            foreach (var row in top)
                TopProducts.Add(new TopProductRow(row.Name, row.Quantity, row.Value));

            var low = await db.Products
                .AsNoTracking()
                .Where(p => p.CompanyId == companyId && p.IsActive && p.ReorderLevel > 0m)
                .Select(p => new
                {
                    p.Name,
                    OnHand = db.StockLevels
                        .Where(s => s.ProductId == p.Id && s.WarehouseId == warehouseId)
                        .Sum(s => (decimal?)s.Quantity) ?? 0m,
                    p.ReorderLevel,
                })
                .Where(r => r.OnHand <= r.ReorderLevel)
                .OrderBy(r => r.OnHand)
                .Take(10)
                .ToListAsync();

            LowStock.Clear();
            foreach (var row in low)
                LowStock.Add(new LowStockRow(row.Name, row.OnHand, row.ReorderLevel));
            LowStockCount = LowStock.Count;
        }
        finally
        {
            IsBusy = false;
        }
    }
}
