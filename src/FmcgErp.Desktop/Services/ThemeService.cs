using System.Windows;

namespace FmcgErp.Desktop.Services;

public enum AppTheme
{
    Light,
    Dark,
}

public interface IThemeService
{
    AppTheme Current { get; }
    void Apply(AppTheme theme);
    AppTheme Toggle();
}

/// <summary>
/// Swaps the palette dictionary in slot 0 of the application resources. Every colour in the app
/// is bound with DynamicResource, so replacing that one dictionary re-themes open windows live.
/// </summary>
public class ThemeService : IThemeService
{
    private const int PaletteSlot = 0;

    public AppTheme Current { get; private set; } = AppTheme.Light;

    public void Apply(AppTheme theme)
    {
        var uri = new Uri(
            theme == AppTheme.Dark ? "Themes/Dark.xaml" : "Themes/Light.xaml",
            UriKind.Relative);

        var dictionaries = Application.Current.Resources.MergedDictionaries;
        var palette = new ResourceDictionary { Source = uri };

        if (dictionaries.Count > PaletteSlot)
            dictionaries[PaletteSlot] = palette;
        else
            dictionaries.Insert(PaletteSlot, palette);

        Current = theme;
    }

    public AppTheme Toggle()
    {
        Apply(Current == AppTheme.Dark ? AppTheme.Light : AppTheme.Dark);
        return Current;
    }
}
