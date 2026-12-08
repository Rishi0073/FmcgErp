using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FmcgErp.Desktop.Services;

namespace FmcgErp.Desktop.ViewModels;

public enum ShellPage
{
    Dashboard,
    Billing,
    BillHistory,
    Orders,
    Customers,
    Finance,
    Feriwalas,
    Products,
    Reports,
    Settings,
}

public partial class ShellViewModel : ObservableObject
{
    private readonly IThemeService _theme;
    private readonly ISessionService _session;

    public ShellViewModel(
        IThemeService theme,
        ISessionService session,
        BillingViewModel billing,
        ProductsViewModel products,
        DashboardViewModel dashboard,
        SettingsViewModel settings,
        CustomersViewModel customers,
        FinanceViewModel finance,
        BillHistoryViewModel billHistory,
        OrdersViewModel orders)
    {
        _theme = theme;
        _session = session;

        Billing = billing;
        Products = products;
        Dashboard = dashboard;
        Settings = settings;
        Customers = customers;
        Finance = finance;
        BillHistory = billHistory;
        Orders = orders;
    }

    public BillingViewModel Billing { get; }
    public ProductsViewModel Products { get; }
    public DashboardViewModel Dashboard { get; }
    public SettingsViewModel Settings { get; }
    public CustomersViewModel Customers { get; }
    public FinanceViewModel Finance { get; }
    public BillHistoryViewModel BillHistory { get; }
    public OrdersViewModel Orders { get; }

    // Billing opens first: it is what the app is for.
    [ObservableProperty] private ShellPage _currentPage = ShellPage.Billing;
    [ObservableProperty] private bool _isDarkTheme;

    public string CompanyName => _session.Company?.Name ?? "";
    public string UserName => _session.User?.FullName ?? "";
    public string UserRole => _session.User?.Role.ToString() ?? "";

    /// <summary>Only an Owner/Admin can hop between shops — a cashier has no reason to.</summary>
    public bool CanSwitchShop => _session.Can(FmcgErp.Domain.UserRole.Admin);

    /// <summary>True while any open bill has items on it, so switching shop can warn first.</summary>
    public bool HasUnfinishedBill => Billing.Tabs.Any(t => !t.IsEmpty);

    public bool IsDashboard => CurrentPage == ShellPage.Dashboard;
    public bool IsBilling => CurrentPage == ShellPage.Billing;
    public bool IsProducts => CurrentPage == ShellPage.Products;
    public bool IsSettings => CurrentPage == ShellPage.Settings;
    public bool IsCustomers => CurrentPage == ShellPage.Customers;

    public bool IsFinance => CurrentPage == ShellPage.Finance;
    public bool IsBillHistory => CurrentPage == ShellPage.BillHistory;
    public bool IsOrders => CurrentPage == ShellPage.Orders;

    /// <summary>True for the sections that are still to be built, which show a placeholder.</summary>
    public bool IsPlaceholder =>
        CurrentPage is ShellPage.Feriwalas or ShellPage.Reports;

    public string PlaceholderTitle => CurrentPage switch
    {
        ShellPage.Feriwalas => "Feriwalas",
        ShellPage.Reports => "Reports",
        _ => "",
    };

    public string PlaceholderDetail => CurrentPage switch
    {
        ShellPage.Feriwalas => "Stock issue and return, daily settlement, vendor ledger and route management.",
        ShellPage.Reports => "Sales, profit, stock and GST reports with Excel and PDF export.",
        _ => "",
    };

    public async Task LoadAsync()
    {
        await Billing.LoadAsync();
        await Dashboard.LoadAsync();
    }

    [RelayCommand]
    public async Task NavigateAsync(ShellPage page)
    {
        CurrentPage = page;

        // Refresh on arrival rather than on a timer — this data is only read when visible.
        if (page == ShellPage.Dashboard) await Dashboard.LoadAsync();
        if (page == ShellPage.Products) await Products.LoadAsync();
        if (page == ShellPage.Customers) await Customers.LoadAsync();
        if (page == ShellPage.Finance) await Finance.LoadAsync();
        if (page == ShellPage.BillHistory) await BillHistory.LoadAsync();
        if (page == ShellPage.Orders) await Orders.LoadAsync();
    }

    partial void OnCurrentPageChanged(ShellPage value)
    {
        // An empty name means "everything changed", which repaints every Is… flag and the
        // placeholder text in one go. Listing them by hand meant adding a page and silently
        // forgetting its line, leaving the screen blank with no error anywhere.
        OnPropertyChanged(string.Empty);
        OnPropertyChanged(nameof(PlaceholderTitle));
        OnPropertyChanged(nameof(PlaceholderDetail));
    }

    [RelayCommand]
    private void ToggleTheme() => IsDarkTheme = _theme.Toggle() == AppTheme.Dark;
}
