using FmcgErp.Desktop.Localization;

namespace FmcgErp.Desktop.Services;

public enum DisplayLanguage { English, Hindi, Tamil }

public interface ILanguageService
{
    DisplayLanguage Current { get; }

    /// <summary>Two-letter code for the current language: "en", "ta", or "hi".</summary>
    string CurrentCode { get; }

    event EventHandler? LanguageChanged;
    Task SetAsync(DisplayLanguage language);

    /// <summary>
    /// Pushes the persisted language into the UI without saving anything.
    ///
    /// Needed because this service is built during startup, before any company's settings are
    /// loaded, so its constructor can only ever see the default. Without a second pass a shop that
    /// chose Hindi or Tamil reopens in English every launch.
    /// </summary>
    void ApplySaved();

    /// <summary>Transliterate a product name using the local offline engine (not AI translation of UI text).</summary>
    Task<string> TransliterateProductAsync(string english, CancellationToken ct = default);
}

/// <summary>
/// Manages the display language for the POS. Setting the language updates
/// <see cref="Tr.CurrentLanguage"/> which refreshes every XAML binding in the application.
///
/// Product transliteration is kept here as a separate concern — it uses the offline
/// letter-mapping engine in <see cref="OfflineLanguagePack"/> and is only invoked
/// explicitly from the product dialog, never during normal billing.
/// </summary>
public sealed class LanguageService : ILanguageService
{
    private readonly IAppSettings _settings;

    public LanguageService(IAppSettings settings)
    {
        _settings = settings;
        // Initialise the binding proxy to match the persisted setting so every window
        // that opens before SetAsync() is called is already in the right language.
        Tr.Instance.CurrentLanguage = Current;
    }

    public DisplayLanguage Current => _settings.Get(SettingKeys.DisplayLanguage) switch
    {
        "hi" => DisplayLanguage.Hindi, "ta" => DisplayLanguage.Tamil, _ => DisplayLanguage.English
    };

    public string CurrentCode => _settings.Get(SettingKeys.DisplayLanguage) switch
    {
        "hi" => "hi", "ta" => "ta", _ => "en"
    };

    public event EventHandler? LanguageChanged;

    public async Task SetAsync(DisplayLanguage language)
    {
        await _settings.SetAsync(SettingKeys.DisplayLanguage, language switch
        {
            DisplayLanguage.Hindi => "hi", DisplayLanguage.Tamil => "ta", _ => "en"
        });

        // Update the binding proxy — this fires PropertyChanged("") which makes every
        // XAML binding re-evaluate its indexer, so the entire UI switches language instantly.
        Tr.Instance.CurrentLanguage = language;

        LanguageChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ApplySaved()
    {
        var saved = Current;
        if (Tr.Instance.CurrentLanguage == saved) return;

        Tr.Instance.CurrentLanguage = saved;
        LanguageChanged?.Invoke(this, EventArgs.Empty);
    }

    public Task<string> TransliterateProductAsync(string english, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(OfflineLanguagePack.Transliterate(english, Current));
    }
}
