using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using FmcgErp.Core.Ai;
using FmcgErp.Core.Billing;
using FmcgErp.Core.Catalog;
using FmcgErp.Core.Inventory;
using FmcgErp.Core.Ledger;
using FmcgErp.Core.Orders;
using FmcgErp.Core.Setup;
using FmcgErp.Data;
using FmcgErp.Desktop.Services;
using FmcgErp.Desktop.ViewModels;
using FmcgErp.Desktop.Views;
using FmcgErp.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace FmcgErp.Tests;

/// <summary>
/// Loads the real Orders page with the app's real styles, opens an order so the editor and its
/// line template render, and fails on any XAML load error or binding error. A bad style name or
/// binding path would otherwise only show up as a crash on the shopkeeper's screen.
/// </summary>
public class OrdersViewRenderTests : IAsyncLifetime
{
    private string _dbFile = "";
    private ServiceProvider _services = null!;

    private sealed class SilentChat : IOrderChatService
    {
        public Task<OrderAnalysis> AnalyseAsync(AiEndpoint endpoint, string message,
            IReadOnlyList<ProductLookup> catalog, CancellationToken ct = default) =>
            Task.FromResult(new OrderAnalysis(Array.Empty<OrderLineDraft>(), null, null));
    }

    private sealed class TestHost : IHost
    {
        public TestHost(IServiceProvider services) => Services = services;
        public IServiceProvider Services { get; }
        public void Dispose() { }
        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class BindingErrors : TraceListener
    {
        public List<string> Messages { get; } = new();
        public override void Write(string? message) { }
        public override void WriteLine(string? message)
        {
            if (!string.IsNullOrWhiteSpace(message)) Messages.Add(message);
        }
    }

    public async Task InitializeAsync()
    {
        _dbFile = Path.Combine(Path.GetTempPath(), $"fmcgerp-render-{Guid.NewGuid():N}.db");

        var services = new ServiceCollection();
        services.AddDbContextFactory<AppDbContext>(o =>
            o.UseSqlite(DbPaths.BuildConnectionString(_dbFile)));
        services.AddSingleton<IStockService, StockService>();
        services.AddSingleton<INumberSeriesService, NumberSeriesService>();
        services.AddSingleton<IPricingService, PricingService>();
        services.AddSingleton<IProductLookupService, ProductLookupService>();
        services.AddSingleton<IInternalNumberService, InternalNumberService>();
        services.AddSingleton<IProductService, ProductService>();
        services.AddSingleton<IBillingService, BillingService>();
        services.AddSingleton<ICustomerLedgerService, CustomerLedgerService>();
        services.AddSingleton<IDatabaseInitializer, DatabaseInitializer>();
        services.AddSingleton<IOrderChatService, SilentChat>();
        services.AddSingleton<IChatOrderService, ChatOrderService>();
        services.AddSingleton<IAppSettings, FakeAppSettings>();
        services.AddSingleton<IPrintService, FakePrintService>();
        services.AddSingleton<IDialogService, FakeDialogService>();
        services.AddSingleton<ISessionService, SessionService>();
        services.AddSingleton<OrdersViewModel>();

        _services = services.BuildServiceProvider();
        await _services.GetRequiredService<IDatabaseInitializer>().InitializeAsync();

        await using var db = await Factory.CreateDbContextAsync();
        ((SessionService)_services.GetRequiredService<ISessionService>()).SignIn(
            await db.Users.FirstAsync(), await db.Companies.FirstAsync(), await db.Warehouses.FirstAsync());
    }

    public async Task DisposeAsync()
    {
        await _services.DisposeAsync();
        try { File.Delete(_dbFile); } catch (IOException) { }
    }

    private IDbContextFactory<AppDbContext> Factory =>
        _services.GetRequiredService<IDbContextFactory<AppDbContext>>();

    private static void Pump(Func<bool> done, int milliseconds = 15000)
    {
        var clock = Stopwatch.StartNew();
        while (!done() && clock.ElapsedMilliseconds < milliseconds)
        {
            Thread.Sleep(10);
        }
    }

    [Fact]
    public async Task TheOrdersPageLoadsRendersAnOpenOrderAndHasNoBindingErrors()
    {
        // Seed one order with two complete lines.
        var orders = _services.GetRequiredService<IChatOrderService>();
        var session = _services.GetRequiredService<ISessionService>();
        var catalog = await _services.GetRequiredService<IProductLookupService>()
            .BrowseAsync(session.CompanyId, session.WarehouseId, false, null, null, 50);
        var order = await orders.CreateAsync(session.CompanyId, null, "Shree Gajanan store\nLays 2\nLeavit 3");
        await orders.SaveAsync(session.CompanyId, new ChatOrderEdit(
            order.Id, order.Version, order.OriginalText, "Shree Gajanan store", "9821444212",
            new[]
            {
                new ChatOrderLineEdit(catalog[0].Id, catalog[0].Name, 2m, 20m, "Lays 2", false),
                new ChatOrderLineEdit(null, "Leavit", 3m, 0m, "Leavit 3", false),
            }));

        Exception? failure = null;
        var errors = new BindingErrors();
        var seen = new List<string>();

        var thread = new Thread(() =>
        {
            try
            {
                PresentationTraceSources.Refresh();
                PresentationTraceSources.DataBindingSource.Listeners.Add(errors);
                PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;

                var app = new FmcgErp.Desktop.App();
                typeof(FmcgErp.Desktop.App)
                    .GetField("_host", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .SetValue(app, new TestHost(_services));

                foreach (var name in new[] { "Light", "Controls" })
                    app.Resources.MergedDictionaries.Add(new ResourceDictionary
                    {
                        Source = new Uri($"pack://application:,,,/FmcgErp;component/Themes/{name}.xaml"),
                    });

                var vm = _services.GetRequiredService<OrdersViewModel>();
                var view = new OrdersView { DataContext = vm };
                var window = new Window { Content = view, Width = 1500, Height = 900 };
                window.Show();

                var load = vm.LoadAsync();
                Pump(() => load.IsCompleted && vm.Rows.Count > 0);
                Assert.Equal(1, vm.Rows.Count);

                vm.SelectedRow = vm.Rows[0];
                Pump(() => vm.HasEditor && vm.Lines.Count == 2);
                Assert.True(vm.HasEditor);
                Assert.Equal(2, vm.Lines.Count);
                Assert.Equal("Order 1", vm.EditTitle);
                Assert.False(vm.CanConfirm);                       // "Leavit" has no price yet

                // The unpriced line must be flagged, and giving it a price must make it ready.
                Assert.True(vm.Lines[1].NeedsAttention);
                vm.Lines[1].PriceText = "12";
                Assert.False(vm.Lines[1].NeedsAttention);

                window.UpdateLayout();

                seen.AddRange(errors.Messages);
                window.Close();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(15000))
        {
            thread.Interrupt();
            throw new TimeoutException("Test thread timed out after 15 seconds.");
        }

        Assert.True(failure is null, failure?.ToString());
        Assert.True(seen.Count == 0, "Binding problems:\n" + string.Join("\n", seen));
    }
}
