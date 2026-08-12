using System.Windows;
using System.Windows.Controls;
using FmcgErp.Core.Sales;
using FmcgErp.Desktop.Services;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace FmcgErp.Desktop.Views;

public partial class DashboardView : UserControl
{
    public DashboardView() => InitializeComponent();

    private async void OnDayClosingClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var history = App.Services.GetRequiredService<ISalesHistoryService>();
            var session = App.Services.GetRequiredService<ISessionService>();

            var closing = await history.GetDayClosingAsync(
                session.CompanyId, DateOnly.FromDateTime(DateTime.Today));

            new DayClosingDialog(closing) { Owner = Window.GetWindow(this) }.ShowDialog();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not build the day closing summary");
            MessageBox.Show(Window.GetWindow(this),
                $"The day's summary could not be worked out.\n\n{ex.Message}",
                "Day closing", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
