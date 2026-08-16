using System.Windows;
using FmcgErp.Core.Setup;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace FmcgErp.Desktop.Views;

/// <summary>Creates a new shop plus its first Owner login, ready to bill immediately.</summary>
public partial class CreateShopDialog : Window
{
    private readonly ICompanyService _companies;

    public CreateShopDialog()
    {
        InitializeComponent();
        _companies = App.Services.GetRequiredService<ICompanyService>();
        Loaded += (_, _) => NameBox.Focus();
    }

    /// <summary>The shop just created, so a caller (e.g. the login screen) can select it immediately.</summary>
    public int? CreatedCompanyId { get; private set; }

    private async void OnCreateClick(object sender, RoutedEventArgs e)
    {
        ErrorText.Visibility = Visibility.Collapsed;

        // The name the cashier typed, captured before anything can fail, so a rejected attempt
        // still leaves a trace of what was tried — a save that silently does nothing must never
        // happen again without at least a line in the log explaining why.
        var attemptedName = NameBox.Text.Trim();

        SaveButton.IsEnabled = false;
        try
        {
            var company = await _companies.CreateAsync(new NewCompanyDetails(
                NameBox.Text, CityBox.Text, StateCodeBox.Text, StateNameBox.Text, PhoneBox.Text,
                OwnerNameBox.Text, UsernameBox.Text, PasswordBox.Password));

            Log.Information("Shop {Name} created (Id {Id}) with owner login {Username}",
                company.Name, company.Id, UsernameBox.Text.Trim());

            CreatedCompanyId = company.Id;
            DialogResult = true;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not create shop {Name}", attemptedName);
            ErrorText.Text = ex.Message;
            ErrorText.Visibility = Visibility.Visible;
        }
        finally
        {
            SaveButton.IsEnabled = true;
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;
}
