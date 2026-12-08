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

    public TransliterateRow(int productId, string englishName, string existingTamil, string existingHindi, string suggestedTamil, string suggestedHindi)
    {
        ProductId = productId;
        EnglishName = englishName;
        HasExistingTamil = !string.IsNullOrWhiteSpace(existingTamil);
        HasExistingHindi = !string.IsNullOrWhiteSpace(existingHindi);

        TamilName = HasExistingTamil ? existingTamil : suggestedTamil;
        HindiName = HasExistingHindi ? existingHindi : suggestedHindi;

        IsApproved = true;
    }
}

public partial class BulkTransliterateViewModel : ObservableObject
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly ISessionService _session;

    public ObservableCollection<TransliterateRow> Rows { get; } = new();

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _loadingText = "Loading...";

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
        LoadingText = "Fetching products...";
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
            
            int processed = 0;
            using var semaphore = new SemaphoreSlim(2); // Max 2 concurrent requests to avoid rate limiting
            var tasks = products.Select(async p =>
            {
                await semaphore.WaitAsync();
                try
                {
                    await Task.Delay(150); // Small delay to avoid API block
                    
                    string existingTamil = p.NameTamil ?? "";
                    string existingHindi = p.NameHindi ?? "";
                    
                    string suggestedTamil = string.IsNullOrWhiteSpace(existingTamil) ? await OnlineTransliterationService.TransliterateAsync(p.Name, DisplayLanguage.Tamil) : existingTamil;
                    string suggestedHindi = string.IsNullOrWhiteSpace(existingHindi) ? await OnlineTransliterationService.TransliterateAsync(p.Name, DisplayLanguage.Hindi) : existingHindi;
                    
                    return new TransliterateRow(p.Id, p.Name, existingTamil, existingHindi, suggestedTamil, suggestedHindi);
                }
                finally
                {
                    semaphore.Release();
                    var count = System.Threading.Interlocked.Increment(ref processed);
                    LoadingText = $"Translating... ({count} / {products.Count})";
                }
            });
            
            var generatedRows = await Task.WhenAll(tasks);
            foreach (var row in generatedRows)
            {
                Rows.Add(row);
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
