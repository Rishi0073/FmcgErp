using System.Windows;
using FmcgErp.Desktop.ViewModels;

namespace FmcgErp.Desktop.Views;

/// <summary>Picks which parked bill to bring back, or which to discard.</summary>
public partial class HeldBillsDialog : Window
{
    public HeldBillsDialog(IReadOnlyList<BillTabViewModel> held)
    {
        InitializeComponent();

        BillsList.ItemsSource = held;
        BillsList.SelectedIndex = 0;

        Loaded += (_, _) => BillsList.Focus();
    }

    public BillTabViewModel? Chosen { get; private set; }

    /// <summary>True when the cashier chose to discard the bill rather than resume it.</summary>
    public bool DeleteInstead { get; private set; }

    private void OnResumeClick(object sender, RoutedEventArgs e)
    {
        if (BillsList.SelectedItem is not BillTabViewModel tab) return;

        Chosen = tab;
        DialogResult = true;
    }

    private void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (BillsList.SelectedItem is not BillTabViewModel tab) return;

        // Confirmed, because everything rung up on it goes with it.
        var confirm = MessageBox.Show(this,
            $"Delete the held bill for {tab.CustomerLabel}?\n\n" +
            $"{tab.ItemCount} item(s) worth {tab.Total:N2} will be lost.",
            "Delete held bill", MessageBoxButton.YesNo, MessageBoxImage.Warning,
            MessageBoxResult.No);

        if (confirm != MessageBoxResult.Yes) return;

        Chosen = tab;
        DeleteInstead = true;
        DialogResult = true;
    }
}
