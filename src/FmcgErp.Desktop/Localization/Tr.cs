using System.ComponentModel;
using System.Globalization;
using System.Resources;
using FmcgErp.Desktop.Services;

namespace FmcgErp.Desktop.Localization;

/// <summary>
/// Provides localised UI strings to XAML bindings and code-behind.
///
/// XAML usage — bind to the indexer; every binding auto-refreshes when the language changes:
///   Text="{Binding [Sidebar_Dashboard], Source={x:Static l10n:Tr.Instance}}"
///
/// Code-behind usage:
///   Tr.Get("Sidebar_Dashboard")
///
/// Print/receipt usage (independent language):
///   Tr.GetForLanguage("Print_Total", DisplayLanguage.Tamil)
/// </summary>
public sealed class Tr : INotifyPropertyChanged
{
    private static readonly Tr _instance = new();
    public static Tr Instance => _instance;

    private readonly ResourceManager _rm =
        new("FmcgErp.Desktop.Localization.Strings", typeof(Tr).Assembly);

    // Invariant = English (the neutral .resx).
    private CultureInfo _culture = CultureInfo.InvariantCulture;

    private Tr() { }

    /// <summary>
    /// Indexer used by XAML bindings. Returns the localised string for <paramref name="key"/>,
    /// falling back to English if the key is missing in the current culture, and finally to the
    /// key itself so the UI never shows null or an empty label.
    /// </summary>
    public string this[string key] =>
        _rm.GetString(key, _culture)
        ?? _rm.GetString(key, CultureInfo.InvariantCulture)
        ?? key;

    /// <summary>Current display language. Setting this fires PropertyChanged("") which
    /// refreshes every indexer binding in the application.</summary>
    public DisplayLanguage CurrentLanguage
    {
        get => _culture.TwoLetterISOLanguageName switch
        {
            "ta" => DisplayLanguage.Tamil,
            "hi" => DisplayLanguage.Hindi,
            _ => DisplayLanguage.English,
        };
        set
        {
            var culture = ToCulture(value);
            if (Equals(_culture, culture)) return;
            _culture = culture;
            // An empty property name means "every property changed", which makes WPF re-evaluate
            // every indexer binding in every open window — exactly the "whole UI switches" effect.
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        }
    }

    /// <summary>Shorthand for code-behind: <c>Tr.Get("key")</c>.</summary>
    public static string Get(string key) => _instance[key];

    /// <summary>
    /// Returns the string for a specific language regardless of the current UI language.
    /// Used by the receipt/invoice printer when the print language differs from the UI language.
    /// </summary>
    public static string GetForLanguage(string key, DisplayLanguage language)
    {
        var culture = ToCulture(language);
        return _instance._rm.GetString(key, culture)
               ?? _instance._rm.GetString(key, CultureInfo.InvariantCulture)
               ?? key;
    }

    /// <summary>
    /// Returns the string for a specific language code ("en", "ta", "hi").
    /// Convenience overload for callers that already have the two-letter code.
    /// </summary>
    public static string GetForLanguage(string key, string languageCode) =>
        GetForLanguage(key, languageCode switch
        {
            "ta" => DisplayLanguage.Tamil,
            "hi" => DisplayLanguage.Hindi,
            _ => DisplayLanguage.English,
        });

    /// <summary>
    /// Turns a stored print-language preference into a definite "en" / "hi" / "ta" code.
    ///
    /// The saved setting may be <c>"pos"</c> — "print in whatever language the counter is in" —
    /// and an old bill may carry no language at all. Both mean the same thing here: follow the
    /// screen, which is a question only answerable at the moment of printing.
    /// </summary>
    public static string ResolveCode(string? languageCode) => languageCode switch
    {
        "ta" => "ta",
        "hi" => "hi",
        "en" => "en",
        _ => _instance.CurrentLanguage switch
        {
            DisplayLanguage.Tamil => "ta",
            DisplayLanguage.Hindi => "hi",
            _ => "en",
        },
    };

    public event PropertyChangedEventHandler? PropertyChanged;

    private static CultureInfo ToCulture(DisplayLanguage language) => language switch
    {
        DisplayLanguage.Tamil => new CultureInfo("ta"),
        DisplayLanguage.Hindi => new CultureInfo("hi"),
        _ => CultureInfo.InvariantCulture,
    };
}
