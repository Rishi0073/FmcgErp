using System.Windows;
using System.Windows.Controls;

namespace FmcgErp.Desktop.Views;

public partial class ShortcutHelpDialog : Window
{
    /// <summary>
    /// Built in code rather than XAML so the list stays a single flat table that is obvious to
    /// extend when a shortcut is added.
    /// </summary>
    private static readonly (string Key, string Action)[] Shortcuts =
    [
        ("F1", "This help"),
        ("F2", "Focus the search / scan box"),
        ("F3", "Add a product"),
        ("F4", "Quick Sale — price and quantity only"),
        ("F5", "Edit the price of the selected line"),
        ("F6", "Edit the quantity of the selected line"),
        ("F7", "Hold this bill and start a new one"),
        ("F8", "Payment"),
        ("F9", "Save and print"),
        ("F10", "New bill"),
        ("", ""),
        ("Ctrl+N", "New bill"),
        ("Ctrl+Tab", "Next bill"),
        ("Ctrl+Shift+Tab", "Previous bill"),
        ("Ctrl+W", "Close the current bill"),
        ("Ctrl+D", "Switch light / dark theme"),
        ("", ""),
        ("Del", "Remove the selected line"),
        ("Esc", "Close the search list or a popup"),
        ("↑ ↓", "Move through search results"),
        ("3*code", "Scan shorthand — adds three of that item"),
    ];

    public ShortcutHelpDialog()
    {
        InitializeComponent();

        foreach (var (key, action) in Shortcuts)
        {
            if (key.Length == 0)
            {
                Rows.Children.Add(new Border
                {
                    Style = (Style)FindResource("Divider"),
                    Margin = new Thickness(0, 10, 0, 10),
                });
                continue;
            }

            var row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var chip = new Border
            {
                Style = (Style)FindResource("Key"),
                Child = new TextBlock { Text = key, Style = (Style)FindResource("KeyText") },
            };
            Grid.SetColumn(chip, 0);

            var text = new TextBlock
            {
                Text = action,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
            };
            Grid.SetColumn(text, 1);

            row.Children.Add(chip);
            row.Children.Add(text);
            Rows.Children.Add(row);
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
