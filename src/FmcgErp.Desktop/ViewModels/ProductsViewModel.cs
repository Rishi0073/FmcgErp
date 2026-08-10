using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FmcgErp.Core.Catalog;
using FmcgErp.Data;
using FmcgErp.Desktop.Services;
using FmcgErp.Domain;
using Microsoft.EntityFrameworkCore;

namespace FmcgErp.Desktop.ViewModels;

public sealed record ProductRow(
    int Id,
    string Sku,
    string Name,
    string? Barcode,
    string? Brand,
    string? Category,
    string? Hsn,
    decimal GstRate,
    string Uom,
    decimal PurchasePrice,
    decimal Mrp,
    decimal RetailPrice,
    decimal WholesalePrice,
    decimal FeriwalaPrice,
    decimal StockOnHand,
    decimal ReorderLevel,
    int BarcodeCount = 0)
{
    public bool IsLowStock => ReorderLevel > 0m && StockOnHand <= ReorderLevel;
    public decimal StockValue => StockOnHand * PurchasePrice;

    /// <summary>"+2 more" next to the primary code when a product carries several.</summary>
    public string ExtraBarcodeLabel => BarcodeCount > 1 ? $"  +{BarcodeCount - 1} more" : "";
}

public partial class ProductsViewModel : ObservableObject
{
    private const int PageSize = 200;

    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly ISessionService _session;

    private readonly IAppSettings _settings;

    public ProductsViewModel(
        IDbContextFactory<AppDbContext> dbFactory, ISessionService session, IAppSettings settings)
    {
        _dbFactory = dbFactory;
        _session = session;
        _settings = settings;
    }

    public ObservableCollection<ProductRow> Products { get; } = new();

    public bool IsGstEnabled => _session.IsGstEnabled;

    // Owner-chosen, neutral names for the three price columns.
    public string PriceLevel1Name => _settings.PriceLevelName(PriceTier.Retail);
    public string PriceLevel2Name => _settings.PriceLevelName(PriceTier.Wholesale);
    public string PriceLevel3Name => _settings.PriceLevelName(PriceTier.Feriwala);

    [ObservableProperty] private string _filter = "";
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private int _totalCount;
    [ObservableProperty] private string _summary = "";

    partial void OnFilterChanged(string value) => _ = LoadAsync();

    /// <summary>
    /// Loads at most one page. A wholesale catalogue can run past 100,000 lines, so the grid is
    /// never handed the whole table — the cashier filters down to what they need instead.
    /// </summary>
    [RelayCommand]
    public async Task LoadAsync()
    {
        if (_session.CompanyId == 0) return;

        IsBusy = true;
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            var companyId = _session.CompanyId;
            var warehouseId = _session.WarehouseId;

            var query = db.Products.AsNoTracking().Where(p => p.CompanyId == companyId);

            var key = SearchKeys.Normalize(Filter);
            if (key.Length > 0)
            {
                query = query.Where(p =>
                    p.SearchKey.Contains(key)
                    || p.Sku.Contains(Filter)
                    || p.Barcodes.Any(b => b.Barcode == Filter.Trim()));
            }

            TotalCount = await query.CountAsync();

            var rows = await query
                .OrderBy(p => p.Name)
                .Take(PageSize)
                .Select(p => new ProductRow(
                    p.Id,
                    p.Sku,
                    p.Name,
                    p.Barcodes.Where(b => b.IsPrimary).Select(b => b.Barcode).FirstOrDefault(),
                    p.Brand!.Name,
                    p.Category!.Name,
                    p.HsnCode,
                    p.GstRate,
                    p.Uom!.Code,
                    p.PurchasePrice,
                    p.Mrp,
                    p.RetailPrice,
                    p.WholesalePrice,
                    p.FeriwalaPrice,
                    db.StockLevels
                        .Where(s => s.ProductId == p.Id && s.WarehouseId == warehouseId)
                        .Sum(s => (decimal?)s.Quantity) ?? 0m,
                    p.ReorderLevel,
                    p.Barcodes.Count))
                .ToListAsync();

            Products.Clear();
            foreach (var row in rows) Products.Add(row);

            Summary = TotalCount > rows.Count
                ? $"Showing {rows.Count} of {TotalCount:N0} products — type to narrow the list"
                : $"{TotalCount:N0} product{(TotalCount == 1 ? "" : "s")}";
        }
        finally
        {
            IsBusy = false;
        }
    }
}
