using System.Windows;
using FmcgErp.Desktop.Services;
using FmcgErp.Domain;

namespace FmcgErp.Desktop.Views;

public partial class TransliterateReviewDialog : Window
{
    public string TamilText { get; private set; } = "";
    public string HindiText { get; private set; } = "";

    public TransliterateReviewDialog(string englishName)
    {
        InitializeComponent();
        
        EnglishNameBlock.Text = englishName;
        
        // Generate suggestions
        TamilBox.Text = OfflineLanguagePack.Transliterate(englishName, DisplayLanguage.Tamil);
        HindiBox.Text = OfflineLanguagePack.Transliterate(englishName, DisplayLanguage.Hindi);
        
        TamilBox.SelectAll();
        TamilBox.Focus();
    }

    private void OnAcceptClick(object sender, RoutedEventArgs e)
    {
        TamilText = TamilBox.Text.Trim();
        HindiText = HindiBox.Text.Trim();
        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}
