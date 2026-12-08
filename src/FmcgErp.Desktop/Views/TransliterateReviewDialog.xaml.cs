using System.Windows;
using System.Threading.Tasks;
using FmcgErp.Desktop.Services;
using FmcgErp.Domain;

namespace FmcgErp.Desktop.Views;

public partial class TransliterateReviewDialog : Window
{
    public string TamilText { get; private set; } = "";
    public string HindiText { get; private set; } = "";
    private readonly string _englishName;

    public TransliterateReviewDialog(string englishName)
    {
        InitializeComponent();
        _englishName = englishName;
        EnglishNameBlock.Text = englishName;
        
        TamilBox.Text = "Loading...";
        HindiBox.Text = "Loading...";
        
        Loaded += async (s, e) => await LoadTransliterationsAsync();
    }
    
    private async Task LoadTransliterationsAsync()
    {
        var tamilTask = OnlineTransliterationService.TransliterateAsync(_englishName, DisplayLanguage.Tamil);
        var hindiTask = OnlineTransliterationService.TransliterateAsync(_englishName, DisplayLanguage.Hindi);
        
        TamilBox.Text = await tamilTask;
        HindiBox.Text = await hindiTask;
        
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
