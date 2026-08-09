using System.Windows;
using FmcgErp.Core.Catalog;
using FmcgErp.Desktop.Views;

namespace FmcgErp.Desktop.Services;

public readonly record struct QuantityPromptResult(
    bool Confirmed,
    decimal Quantity,
    decimal UnitPrice);

/// <summary>
/// Asks the cashier for a quantity. Behind an interface so the billing view-model stays free of
/// window handling and can be exercised in tests without a UI thread.
/// </summary>
public interface IQuantityPrompt
{
    QuantityPromptResult Ask(ProductLookup product, decimal suggestedPrice, decimal initialQuantity = 1m);
}

public class QuantityPromptService : IQuantityPrompt
{
    public QuantityPromptResult Ask(
        ProductLookup product, decimal suggestedPrice, decimal initialQuantity = 1m)
    {
        var dialog = new QuantityDialog(product, suggestedPrice, initialQuantity)
        {
            Owner = Application.Current.Windows.OfType<Window>()
                        .FirstOrDefault(w => w.IsActive)
                    ?? Application.Current.MainWindow,
        };

        return dialog.ShowDialog() == true
            ? new QuantityPromptResult(true, dialog.Quantity, dialog.UnitPrice)
            : new QuantityPromptResult(false, 0m, 0m);
    }
}
