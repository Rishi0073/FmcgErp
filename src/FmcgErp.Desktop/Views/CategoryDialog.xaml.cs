using System.Windows;
using FmcgErp.Desktop.Localization;

namespace FmcgErp.Desktop.Views;

/// <summary>Adds a category, or renames, reorders or hides an existing one.</summary>
public partial class CategoryDialog : Window
{
    private readonly bool _isEdit;

    /// <summary>Opens ready to create a category.</summary>
    public CategoryDialog() : this(null) { }

    /// <summary>Opens on an existing category.</summary>
    public CategoryDialog(string? existingName)
    {
        InitializeComponent();

        _isEdit = existingName is not null;

        TitleText.Text = _isEdit ? Tr.Get("Category_EditTitle") : Tr.Get("Category_NewTitle");
        Title = TitleText.Text;
        SubtitleText.Text = _isEdit
            ? Tr.Get("Category_EditSubtitle")
            : Tr.Get("Category_NewSubtitle");

        NameBox.Text = existingName ?? "";
        EditActions.Visibility = _isEdit ? Visibility.Visible : Visibility.Collapsed;

        Loaded += (_, _) =>
        {
            NameBox.Focus();
            NameBox.SelectAll();
        };
    }

    public string CategoryName { get; private set; } = "";

    /// <summary>-1 to move up the strip, +1 down, 0 for no move.</summary>
    public int MoveDelta { get; private set; }

    public bool HideRequested { get; private set; }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();
        if (name.Length == 0)
        {
            ErrorText.Text = Tr.Get("Category_NameError");
            ErrorText.Visibility = Visibility.Visible;
            NameBox.Focus();
            return;
        }

        CategoryName = name;
        DialogResult = true;
    }

    private void OnMoveUpClick(object sender, RoutedEventArgs e) => CloseWithMove(-1);

    private void OnMoveDownClick(object sender, RoutedEventArgs e) => CloseWithMove(1);

    private void CloseWithMove(int delta)
    {
        CategoryName = NameBox.Text.Trim();
        MoveDelta = delta;
        DialogResult = true;
    }

    private void OnHideClick(object sender, RoutedEventArgs e)
    {
        var confirm = MessageBox.Show(this,
            Tr.Get("Category_HideConfirm"),
            Tr.Get("Category_HideTitle"), MessageBoxButton.YesNo, MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes) return;

        CategoryName = NameBox.Text.Trim();
        HideRequested = true;
        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;
}
