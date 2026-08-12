using System.IO;
using System.Windows;
using System.Windows.Threading;
using FmcgErp.Core.Billing;
using FmcgErp.Core.Catalog;
using FmcgErp.Core.Finance;
using FmcgErp.Core.Inventory;
using FmcgErp.Core.Ledger;
using FmcgErp.Core.Sales;
using FmcgErp.Core.Setup;
using FmcgErp.Data;
using FmcgErp.Desktop.Services;
using FmcgErp.Desktop.ViewModels;
using FmcgErp.Desktop.Views;
using FmcgErp.Printing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;

namespace FmcgErp.Desktop;

public partial class App : Application
{
    private IHost? _host;

    public static IServiceProvider Services =>
        ((App)Current)._host?.Services
        ?? throw new InvalidOperationException("Host is not started.");

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.File(
                Path.Combine(DbPaths.DataDirectory, "logs", "fmcgerp-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 30)
            .CreateLogger();

        // A crash on the UI thread must not silently kill the till mid-bill.
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Log.Fatal(args.ExceptionObject as Exception, "Unhandled non-UI exception");

        _host = Host.CreateDefaultBuilder()
            .UseSerilog()
            .ConfigureServices(ConfigureServices)
            .Build();

        await _host.StartAsync();

        try
        {
            await _host.Services.GetRequiredService<IDatabaseInitializer>().InitializeAsync();
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "Database initialisation failed");
            MessageBox.Show(
                $"Could not open the database.\n\n{ex.Message}\n\nLocation: {DbPaths.DatabaseFile}",
                "FMCG ERP", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        _host.Services.GetRequiredService<IThemeService>().Apply(AppTheme.Light);

        var login = _host.Services.GetRequiredService<LoginWindow>();
        login.Show();
    }

    private static void ConfigureServices(HostBuilderContext context, IServiceCollection services)
    {
        // A factory rather than a scoped context: WPF has no request scope, and every screen
        // needs a short-lived context it owns rather than one shared across the whole app.
        services.AddDbContextFactory<AppDbContext>(options =>
            options.UseSqlite(DbPaths.BuildConnectionString()));

        services.AddSingleton<ISessionService, SessionService>();
        services.AddSingleton<IThemeService, ThemeService>();
        services.AddSingleton<IDialogService, DialogService>();
        services.AddSingleton<IAppSettings, AppSettingsService>();

        services.AddSingleton<IStockService, StockService>();
        services.AddSingleton<INumberSeriesService, NumberSeriesService>();
        services.AddSingleton<IPricingService, PricingService>();
        services.AddSingleton<IProductLookupService, ProductLookupService>();
        services.AddSingleton<IInternalNumberService, InternalNumberService>();
        services.AddSingleton<IProductService, ProductService>();
        services.AddSingleton<ICategoryService, CategoryService>();
        services.AddSingleton<IProductCsvService, ProductCsvService>();
        services.AddSingleton<IBillingService, BillingService>();
        services.AddSingleton<IHeldBillService, HeldBillService>();
        services.AddSingleton<ICustomerLedgerService, CustomerLedgerService>();
        services.AddSingleton<ISalesHistoryService, SalesHistoryService>();
        services.AddSingleton<ISalesReturnService, SalesReturnService>();
        services.AddSingleton<IVoucherService, VoucherService>();
        services.AddSingleton<IFinancialSummaryService, FinancialSummaryService>();
        services.AddSingleton<IDatabaseInitializer, DatabaseInitializer>();

        services.AddSingleton<IInvoicePdfService, InvoicePdfService>();
        services.AddSingleton<IPrintService, PrintService>();
        services.AddSingleton<IUpiQrService, UpiQrService>();

        services.AddTransient<LoginViewModel>();

        // One shell, one of each page. Singletons because screens hand work to each other —
        // repeating a bill from Customers has to land on the till the user is actually looking
        // at, and a transient registration would quietly build a second, invisible one.
        services.AddSingleton<ShellViewModel>();
        services.AddSingleton<BillingViewModel>();
        services.AddSingleton<ProductsViewModel>();
        services.AddSingleton<DashboardViewModel>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<CustomersViewModel>();
        services.AddSingleton<FinanceViewModel>();

        services.AddTransient<LoginWindow>();
        services.AddTransient<ShellWindow>();
    }

    private static void OnDispatcherUnhandledException(
        object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error(e.Exception, "Unhandled UI exception");
        MessageBox.Show(
            $"Something went wrong.\n\n{e.Exception.Message}\n\n" +
            $"The details were written to the log so nothing is lost.",
            "FMCG ERP", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        if (_host is not null)
        {
            await _host.StopAsync(TimeSpan.FromSeconds(3));
            _host.Dispose();
        }

        await Log.CloseAndFlushAsync();
        base.OnExit(e);
    }
}
