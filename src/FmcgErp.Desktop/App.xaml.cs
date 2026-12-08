using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using FmcgErp.Core.Ai;
using FmcgErp.Core.Orders;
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

    /// <summary>
    /// Named so it is the same handle across every process on this machine, not just within
    /// one — that is what lets a second launch detect the first one at all.
    /// </summary>
    private const string SingleInstanceMutexName = "FmcgErp-SingleInstance-9F3B2C1A";

    private Mutex? _singleInstanceMutex;

    public static IServiceProvider Services =>
        ((App)Current)._host?.Services
        ?? throw new InvalidOperationException("Host is not started.");

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Two copies of this app writing to the same SQLite file is exactly how a shop's data
        // gets silently corrupted or reverted — one process's connection can checkpoint stale
        // state back over the other's fresh writes. Refusing a second launch outright makes that
        // impossible rather than relying on the cashier to remember to close the old window.
        // An abandoned mutex from a process that was killed rather than closed is still safely
        // reclaimed here — the OS marks it abandoned and this call succeeds regardless.
        _singleInstanceMutex = new Mutex(true, SingleInstanceMutexName, out var isFirstInstance);
        if (!isFirstInstance)
        {
            MessageBox.Show(
                "FMCG ERP is already open.\n\n" +
                "Only one copy can run at a time — running two at once against the same shop " +
                "data is what causes it to go wrong. Switch to the window that's already open " +
                "instead of opening another one.",
                "Already running", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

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
        _host.Services.GetRequiredService<IUiTranslationService>();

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

        await BackupOnceTodayAsync();

        _host.Services.GetRequiredService<IThemeService>().Apply(AppTheme.Light);
        _host.Services.GetRequiredService<WifiBillingServer>();

        var login = _host.Services.GetRequiredService<LoginWindow>();
        login.Show();
    }

    /// <summary>
    /// One automatic safety net a day, every shop included in a single file — so there is never
    /// a day where the only copy of the data is the live file the app happens to be writing to.
    /// Never blocks getting to the login screen: a failed backup is worth knowing about, but not
    /// worth losing a day's billing over.
    /// </summary>
    private async Task BackupOnceTodayAsync()
    {
        try
        {
            var backups = _host!.Services.GetRequiredService<IBackupService>();
            var alreadyToday = backups.GetBackups()
                .Any(b => b.CreatedAtUtc.ToLocalTime().Date == DateTime.Now.Date);

            if (!alreadyToday)
            {
                var path = await backups.BackupNowAsync();
                Log.Information("Automatic daily backup written to {Path}", path);
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Automatic startup backup failed");
        }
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
        services.AddSingleton<ILanguageService, LanguageService>();
        services.AddSingleton<IUiTranslationService, UiTranslationService>();

        services.AddSingleton<IStockService, StockService>();
        services.AddSingleton<INumberSeriesService, NumberSeriesService>();
        services.AddSingleton<IPricingService, PricingService>();
        services.AddSingleton<IProductLookupService, ProductLookupService>();
        services.AddSingleton<IInternalNumberService, InternalNumberService>();
        services.AddSingleton<IProductService, ProductService>();
        services.AddSingleton<ICategoryService, CategoryService>();
        services.AddSingleton<IProductCsvService, ProductCsvService>();
        services.AddSingleton<IBillingService, BillingService>();
        services.AddSingleton<IBillHistoryService, BillHistoryService>();
        services.AddSingleton<IHeldBillService, HeldBillService>();
        services.AddSingleton<ICustomerLedgerService, CustomerLedgerService>();
        services.AddSingleton<ISalesHistoryService, SalesHistoryService>();
        services.AddSingleton<ISalesReturnService, SalesReturnService>();
        services.AddSingleton<IVoucherService, VoucherService>();
        services.AddSingleton<IFinancialSummaryService, FinancialSummaryService>();
        services.AddSingleton<IDatabaseInitializer, DatabaseInitializer>();
        services.AddSingleton<ICompanyService, CompanyService>();
        services.AddSingleton<IBackupService, BackupService>();
        services.AddSingleton<IOrderChatService>(_ => new OrderChatService());
        services.AddSingleton<IChatOrderService, ChatOrderService>();

        services.AddSingleton<IInvoicePdfService, InvoicePdfService>();
        services.AddSingleton<IPrintService, PrintService>();
        services.AddSingleton<IUpiQrService, UpiQrService>();

        services.AddTransient<LoginViewModel>();

        // Wi-Fi (Remote Billing)
        services.AddSingleton<WifiBillingServer>();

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
        services.AddSingleton<BillHistoryViewModel>();
        services.AddSingleton<OrdersViewModel>();

        services.AddTransient<BulkTransliterateViewModel>();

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
            // A closing shop is exactly when the day's work just finished — the most valuable
            // moment to have a safe copy of, and one the once-a-day startup backup would
            // otherwise miss entirely if the app is never reopened before the next calendar day.
            // Best-effort only: a slow or failing backup must never be the reason the app hangs
            // on the way out.
            try
            {
                var backups = _host.Services.GetRequiredService<IBackupService>();
                var path = await backups.BackupNowAsync().WaitAsync(TimeSpan.FromSeconds(5));
                Log.Information("Backup on exit written to {Path}", path);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Backup on exit failed");
            }

            await _host.StopAsync(TimeSpan.FromSeconds(3));
            _host.Dispose();
        }

        await Log.CloseAndFlushAsync();

        // Release explicitly rather than only disposing: a mutex this process owns has to let go
        // before the process actually exits, so the very next launch does not have to wait for
        // Windows to notice the process is gone.
        try { _singleInstanceMutex?.ReleaseMutex(); } catch (ApplicationException) { }
        _singleInstanceMutex?.Dispose();

        base.OnExit(e);
    }
}
