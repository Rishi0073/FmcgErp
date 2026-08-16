namespace FmcgErp.Desktop.Services;

/// <summary>
/// Marker interface retained for DI compatibility. The visual-tree-walking translation
/// approach has been replaced by explicit XAML bindings to <see cref="Localization.Tr"/>.
/// Resolving this service on startup ensures the language is initialised via
/// <see cref="LanguageService"/>'s constructor.
/// </summary>
public interface IUiTranslationService { }

/// <summary>
/// Placeholder that does nothing. The actual UI translation is now handled by
/// .resx resource files and XAML bindings to <see cref="Localization.Tr.Instance"/>.
/// </summary>
public sealed class UiTranslationService : IUiTranslationService
{
    public UiTranslationService(ILanguageService language)
    {
        // The LanguageService constructor already initialises Tr.Instance.CurrentLanguage.
        // Keeping this dependency ensures LanguageService is resolved and initialised
        // before any window opens.
    }
}
