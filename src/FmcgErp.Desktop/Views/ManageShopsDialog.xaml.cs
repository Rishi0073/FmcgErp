using System.Windows;
using System.Windows.Controls;
using FmcgErp.Core.Setup;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using FmcgErp.Desktop.Localization;

namespace FmcgErp.Desktop.Views;

/// <summary>
/// Lists every shop, lets the Owner create a new one, and deactivates/reactivates without
/// touching a single row of a shop's own data — deactivation only hides it from the login
/// picker.
/// </summary>
public partial class ManageShopsDialog : Window
{
    private readonly ICompanyService _companies;

    public ManageShopsDialog()
    {
        InitializeComponent();
        _companies = App.Services.GetRequiredService<ICompanyService>();
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        Grid.ItemsSource = await _companies.GetAllAsync();
    }

    private async void OnNewShopClick(object sender, RoutedEventArgs e)
    {
        var dialog = new CreateShopDialog { Owner = this };
        if (dialog.ShowDialog() == true) await LoadAsync();
    }

    private async void OnToggleActiveClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: CompanyRow row }) return;

        var goingActive = !row.IsActive;
        var verb = goingActive ? "reactivate" : "deactivate";

        if (!goingActive && MessageBox.Show(this,
                string.Format(Tr.Get("ManageShops_DeactivateConfirmDesc"), row.Name),
                Tr.Get("ManageShops_DeactivateConfirmTitle"), MessageBoxButton.YesNo, MessageBoxImage.Warning)
            != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            await _companies.SetActiveAsync(row.Id, goingActive);
            await LoadAsync();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not {Verb} shop {Id}", verb, row.Id);
            MessageBox.Show(this, ex.Message, Tr.Get("ManageShops_Cannot") + " " + verb,
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>
    /// Only ever offered for a shop that never actually got used — anything with a bill, a
    /// product or a customer on it is refused by the service itself, not just hidden here.
    /// </summary>
    private async void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: CompanyRow row }) return;

        if (!await _companies.CanDeleteAsync(row.Id))
        {
            MessageBox.Show(this,
                string.Format(Tr.Get("ManageShops_CannotDeleteDesc"), row.Name),
                Tr.Get("ManageShops_CannotDeleteTitle"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var confirm = new ReasonDialog(Tr.Get("ManageShops_DeleteShopTitle"),
            string.Format(Tr.Get("ManageShops_DeleteShopDesc"), row.Name),
            fieldLabel: Tr.Get("ManageShops_TypeShopName"),
            confirmButtonText: Tr.Get("ManageShops_DeletePermanently"),
            emptyFieldError: Tr.Get("ManageShops_ErrorTypeShopName"))
        { Owner = this };

        if (confirm.ShowDialog() != true) return;

        if (confirm.Reason != row.Name)
        {
            MessageBox.Show(this, Tr.Get("ManageShops_DeleteNameMismatch"),
                Tr.Get("ManageShops_DeleteShopTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            await _companies.DeleteAsync(row.Id);
            Log.Information("Shop {Name} (Id {Id}) deleted", row.Name, row.Id);
            await LoadAsync();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not delete shop {Id}", row.Id);
            MessageBox.Show(this, ex.Message, Tr.Get("ManageShops_CannotDeleteTitle"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => DialogResult = true;
}
