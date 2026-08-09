using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FmcgErp.Desktop.Services;

namespace FmcgErp.Desktop.ViewModels;

public enum ShellPage
{
    Pos,
    Products,
    Dashboard,
}

public partial class ShellViewModel : ObservableObject
{
    private readonly IThemeService _theme;
    private readonly ISessionService _session;

    public ShellViewModel(
        IThemeService theme,
        ISessionService session,
        PosViewModel pos,
        ProductsViewModel products,
        DashboardViewModel dashboard)
    {
        _theme = theme;
        _session = session;

        Pos = pos;
        Products = products;
        Dashboard = dashboard;
    }

    public PosViewModel Pos { get; }
    public ProductsViewModel Products { get; }
    public DashboardViewModel Dashboard { get; }

    [ObservableProperty] private ShellPage _currentPage = ShellPage.Pos;
    [ObservableProperty] private bool _isDarkTheme;

    public string CompanyName => _session.Company?.Name ?? "";
    public string UserName => _session.User?.FullName ?? "";
    public string UserRole => _session.User?.Role.ToString() ?? "";
    public string WarehouseName => _session.Warehouse?.Name ?? "";
    public string TodayLabel => DateTime.Now.ToString("dddd, dd MMM yyyy");

    public bool IsPosPage => CurrentPage == ShellPage.Pos;
    public bool IsProductsPage => CurrentPage == ShellPage.Products;
    public bool IsDashboardPage => CurrentPage == ShellPage.Dashboard;

    public async Task LoadAsync()
    {
        await Pos.LoadAsync();
        await Dashboard.LoadAsync();
    }

    [RelayCommand]
    private async Task NavigateAsync(ShellPage page)
    {
        CurrentPage = page;

        // Refresh on arrival rather than on a timer — the data is only ever looked at when the
        // page is actually open.
        if (page == ShellPage.Dashboard) await Dashboard.LoadAsync();
        if (page == ShellPage.Products) await Products.LoadAsync();
    }

    partial void OnCurrentPageChanged(ShellPage value)
    {
        OnPropertyChanged(nameof(IsPosPage));
        OnPropertyChanged(nameof(IsProductsPage));
        OnPropertyChanged(nameof(IsDashboardPage));
    }

    [RelayCommand]
    private void ToggleTheme() => IsDarkTheme = _theme.Toggle() == AppTheme.Dark;
}
