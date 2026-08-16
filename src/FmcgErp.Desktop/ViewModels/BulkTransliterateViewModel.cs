using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FmcgErp.Data;
using FmcgErp.Desktop.Services;
using Microsoft.EntityFrameworkCore;

namespace FmcgErp.Desktop.ViewModels;

public partial class TransliterateRow : ObservableObject
{
    public int ProductId { get; }
    public string EnglishName { get; }
    public bool HasExistingTamil { get; }
    public bool HasExistingHindi { get; }

    [ObservableProperty] private string _tamilName = "";
    [ObservableProperty] private string _hindiName = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private bool _isApproved;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private bool _isRejected;

    public string StatusText => IsApproved ? "Approved" : IsRejected ? "Rejected" : "Pending";

    public TransliterateRow(int productId, string englishName, string existingTamil, string existingHindi)
    {
        ProductId = productId;
        EnglishName = englishName;
        HasExistingTamil = !string.IsNullOrWhiteSpace(existingTamil);
        HasExistingHindi = !string.IsNullOrWhiteSpace(existingHindi);

        TamilName = HasExistingTamil ? existingTamil : OfflineLanguagePack.Transliterate(englishName, DisplayLanguage.Tamil);
        HindiName = HasExistingHindi ? existingHindi : OfflineLanguagePack.Transliterate(englishName, DisplayLanguage.Hindi);

        IsApproved = true;
    }
}

public partial class BulkTransliterateViewModel : ObservableObject
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly ISessionService _session;

    public ObservableCollection<TransliterateRow> Rows { get; } = new();

    [ObservableProperty] private bool _isBusy;

    public BulkTransliterateViewModel(IDbContextFactory<AppDbContext> dbFactory, ISessionService session)
    {
        _dbFactory = dbFactory;
        _session = session;
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        if (_session.CompanyId == 0) return;

        IsBusy = true;
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            var products = await db.Products
                .AsNoTracking()
                .Where(p => p.CompanyId == _session.CompanyId 
                            && (string.IsNullOrWhiteSpace(p.NameTamil) || string.IsNullOrWhiteSpace(p.NameHindi)))
                .OrderBy(p => p.Name)
                .ToListAsync();

            Rows.Clear();
            foreach (var p in products)
            {
                Rows.Add(new TransliterateRow(p.Id, p.Name, p.NameTamil ?? "", p.NameHindi ?? ""));
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public void ApproveAll()
    {
        foreach (var row in Rows)
        {
            row.IsApproved = true;
            row.IsRejected = false;
        }
    }

    [RelayCommand]
    public void RejectAll()
    {
        foreach (var row in Rows)
        {
            row.IsApproved = false;
            row.IsRejected = true;
        }
    }

    public async Task<int> SaveAsync()
    {
        var approvedRows = Rows.Where(r => r.IsApproved).ToList();
        if (approvedRows.Count == 0) return 0;

        await using var db = await _dbFactory.CreateDbContextAsync();
        int savedCount = 0;

        foreach (var row in approvedRows)
        {
            var product = await db.Products.FirstOrDefaultAsync(p => p.Id == row.ProductId);
            if (product != null && product.CompanyId == _session.CompanyId)
            {
                // Whatever is in the cell is what gets saved, whether it was suggested, kept from
                // the catalogue or typed over. Skipping already-populated rows here silently threw
                // away corrections made in the grid — the one reason to open this screen on a
                // product that already had a name.
                product.NameTamil = Cell(row.TamilName);
                product.NameHindi = Cell(row.HindiName);
                savedCount++;
            }
        }

        if (savedCount > 0)
        {
            await db.SaveChangesAsync();
        }

        return savedCount;
    }

    /// <summary>
    /// A cleared cell means "this product has no name in that language", which is null rather than
    /// an empty string — the fallback in <c>Product.GetLocalizedName</c> tests for blank either way,
    /// but the column is nullable and every other write path leaves it null.
    /// </summary>
    private static string? Cell(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
