using System.Windows;
using System.Windows.Controls;
using FmcgErp.Desktop.Services;
using FmcgErp.Desktop.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace FmcgErp.Desktop.Views;

public partial class OrdersView : UserControl
{
    private const string DefaultEndpoint = "https://kiraai.vn/api/v1";

    private readonly IAppSettings _settings = App.Services.GetRequiredService<IAppSettings>();

    public OrdersView()
    {
        InitializeComponent();
        Loaded += (_, _) => ShowAiSettings();
    }

    private OrdersViewModel Vm => (OrdersViewModel)DataContext;

    private void ShowAiSettings()
    {
        EndpointBox.Text = _settings.Get(SettingKeys.AiEndpoint) is { Length: > 0 } e ? e : DefaultEndpoint;
        KeyBox.Password = _settings.Get(SettingKeys.AiApiKey) ?? "";
        ModelBox.Text = _settings.Get(SettingKeys.AiModel) ?? "";

        // Open by itself only while something is missing, so it is out of the way once set up.
        AiSettings.IsExpanded = KeyBox.Password.Length == 0 || ModelBox.Text.Length == 0;
    }

    private async void OnSaveAiSettingsClick(object sender, RoutedEventArgs e)
    {
        await _settings.SetAsync(SettingKeys.AiEndpoint, EndpointBox.Text.Trim());
        await _settings.SetAsync(SettingKeys.AiApiKey, KeyBox.Password.Trim());
        await _settings.SetAsync(SettingKeys.AiModel, ModelBox.Text.Trim());
        Vm.StatusText = "AI settings saved.";
    }

    private void OnFilterClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string key }) Vm.FilterKey = key;
    }

    private void OnPasteMultiOrderClick(object sender, RoutedEventArgs e)
    {
        var dialog = new MultiOrderDialog(Vm) { Owner = Window.GetWindow(this) };
        dialog.ShowDialog();
    }
}
