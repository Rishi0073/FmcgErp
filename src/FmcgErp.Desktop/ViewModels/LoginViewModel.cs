using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FmcgErp.Core.Security;
using FmcgErp.Data;
using FmcgErp.Desktop.Services;
using FmcgErp.Desktop.Localization;
using FmcgErp.Domain;
using Microsoft.EntityFrameworkCore;

namespace FmcgErp.Desktop.ViewModels;

public partial class LoginViewModel : ObservableObject
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly ISessionService _session;
    private readonly IAppSettings _settings;
    private readonly ILanguageService _language;

    public LoginViewModel(
        IDbContextFactory<AppDbContext> dbFactory, ISessionService session, IAppSettings settings,
        ILanguageService language)
    {
        _dbFactory = dbFactory;
        _session = session;
        _settings = settings;
        _language = language;
    }

    /// <summary>Raised once the credentials check out, so the window can hand over to the shell.</summary>
    public event Action? SignedIn;

    [ObservableProperty] private string _username = "admin";
    [ObservableProperty] private string _pin = "";
    [ObservableProperty] private string? _errorMessage;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _isPinMode;

    [ObservableProperty] private ObservableCollection<Company> _companies = new();
    [ObservableProperty] private Company? _selectedCompany;

    public async Task LoadAsync()
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        var companies = await db.Companies.Where(c => c.IsActive).OrderBy(c => c.Name).ToListAsync();

        Companies = new ObservableCollection<Company>(companies);
        SelectedCompany = Companies.FirstOrDefault();
    }

    [RelayCommand]
    private void ToggleMode()
    {
        IsPinMode = !IsPinMode;
        ErrorMessage = null;
    }

    /// <summary>
    /// Verifies the credential and opens the session. The password itself is never held on the
    /// view-model — the view passes it in at the moment of the click and it goes out of scope.
    /// </summary>
    public async Task SignInAsync(string password)
    {
        if (IsBusy) return;

        ErrorMessage = null;

        if (SelectedCompany is null)
        {
            ErrorMessage = Tr.Get("Login_ErrorNoCompany");
            return;
        }

        var secret = IsPinMode ? Pin : password;
        if (string.IsNullOrWhiteSpace(Username) || string.IsNullOrEmpty(secret))
        {
            ErrorMessage = IsPinMode ? Tr.Get("Login_ErrorEnterPin") : Tr.Get("Login_ErrorEnterUsernamePassword");
            return;
        }

        IsBusy = true;
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();

            var user = await db.Users.FirstOrDefaultAsync(
                u => u.CompanyId == SelectedCompany.Id
                     && u.Username == Username
                     && u.IsActive);

            var ok = user is not null && (IsPinMode
                ? PasswordHasher.Verify(secret, user.PinHash ?? "", user.PinSalt ?? "")
                : PasswordHasher.Verify(secret, user.PasswordHash, user.PasswordSalt));

            if (!ok || user is null)
            {
                // Deliberately vague: do not reveal whether the username exists.
                ErrorMessage = IsPinMode ? Tr.Get("Login_ErrorIncorrectPin") : Tr.Get("Login_ErrorIncorrectUsernamePassword");
                return;
            }

            var warehouse = await db.Warehouses
                .Where(w => w.CompanyId == SelectedCompany.Id && w.IsActive)
                .OrderByDescending(w => w.IsDefault)
                .FirstOrDefaultAsync();

            if (warehouse is null)
            {
                ErrorMessage = Tr.Get("Login_ErrorNoWarehouse");
                return;
            }

            user.LastLoginUtc = DateTime.UtcNow;
            db.AuditLogs.Add(new AuditLog
            {
                CompanyId = SelectedCompany.Id,
                UserId = user.Id,
                Action = "SignIn",
                Details = IsPinMode ? "PIN" : "Password",
            });
            await db.SaveChangesAsync();

            _session.SignIn(user, SelectedCompany, warehouse);

            // Printer, scanning and price-level settings must be in memory before the till
            // opens — the billing screen reads them as it builds its first bill.
            await _settings.LoadAsync(SelectedCompany.Id);

            // Only now is the saved display language readable, so this is the first moment the UI
            // can be switched to it. LanguageService was constructed long before this and could
            // only see the English default.
            _language.ApplySaved();

            SignedIn?.Invoke();
        }
        finally
        {
            IsBusy = false;
        }
    }
}
