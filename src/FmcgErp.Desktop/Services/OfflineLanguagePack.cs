namespace FmcgErp.Desktop.Services;

/// <summary>
/// Offline product-name transliteration engine. Converts English product names to their
/// phonetic equivalents in Tamil or Hindi script using local letter-mapping tables and
/// a dictionary of common FMCG brand/product words.
///
/// This is TRANSLITERATION (phonetic), not TRANSLATION (meaning):
///   Mixture → மிக்சர் / मिक्सचर  (correct — sounds like "mixture")
///   Mixture → கலவை / मिश्रण       (wrong — translates the meaning)
///
/// UI text localisation is handled separately by .resx resource files via <see cref="Localization.Tr"/>.
/// This class is only invoked from the Product dialog's "AI Transliterate" button.
/// </summary>
public static class OfflineLanguagePack
{
    public static string Transliterate(string english, DisplayLanguage language)
    {
        if (language == DisplayLanguage.English) return english;
        var words = english.Split(' ', StringSplitOptions.None);
        return string.Join(' ', words.Select(word => TransliterateWord(word, language)));
    }

    private static readonly System.Text.RegularExpressions.Regex NumericUnitRegex = new(
        @"^[0-9]+(\.[0-9]+)?(g|kg|mg|ml|l|pc|pcs|gm|m|%)$", 
        System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    private static string TransliterateWord(string word, DisplayLanguage language)
    {
        if (decimal.TryParse(word, out _) || NumericUnitRegex.IsMatch(word))
            return word;

        if (language == DisplayLanguage.Tamil && TamilProductWords.TryGetValue(word, out var tamil))
            return tamil;
        if (language == DisplayLanguage.Hindi && HindiProductWords.TryGetValue(word, out var hindi))
            return hindi;

        var map = language == DisplayLanguage.Hindi ? HindiSounds : TamilSounds;
        var result = new System.Text.StringBuilder();
        for (var i = 0; i < word.Length; i++)
        {
            var pair = i + 1 < word.Length ? word.Substring(i, 2).ToLowerInvariant() : "";
            if (map.TryGetValue(pair, out var sound)) { result.Append(sound); i++; continue; }
            var letter = char.ToLowerInvariant(word[i]).ToString();
            result.Append(map.TryGetValue(letter, out sound) ? sound : word[i].ToString());
        }
        return result.ToString();
    }

    private static readonly Dictionary<string, string> HindiSounds = new()
    {
        ["sh"]="श", ["ch"]="च", ["th"]="थ", ["ph"]="फ", ["aa"]="ा", ["ee"]="ी", ["oo"]="ू",
        ["a"]="अ", ["b"]="ब", ["c"]="क", ["d"]="ड", ["e"]="े", ["f"]="फ", ["g"]="ग", ["h"]="ह",
        ["i"]="ि", ["j"]="ज", ["k"]="क", ["l"]="ल", ["m"]="म", ["n"]="न", ["o"]="ो", ["p"]="प",
        ["q"]="क", ["r"]="र", ["s"]="स", ["t"]="ट", ["u"]="ु", ["v"]="व", ["w"]="व", ["x"]="क्स", ["y"]="य", ["z"]="ज़"
    };
    private static readonly Dictionary<string, string> TamilSounds = new()
    {
        ["sh"]="ஷ", ["ch"]="ச", ["th"]="த்", ["ph"]="ஃப", ["aa"]="ா", ["ee"]="ீ", ["oo"]="ூ",
        ["a"]="அ", ["b"]="ப", ["c"]="க", ["d"]="ட", ["e"]="ே", ["f"]="ஃப", ["g"]="க", ["h"]="ஹ",
        ["i"]="ி", ["j"]="ஜ", ["k"]="க", ["l"]="ல", ["m"]="ம", ["n"]="ன", ["o"]="ோ", ["p"]="ப",
        ["q"]="க", ["r"]="ர", ["s"]="ஸ", ["t"]="ட", ["u"]="ு", ["v"]="வ", ["w"]="வ", ["x"]="க்ஸ்", ["y"]="ய", ["z"]="ஸ"
    };

    // Common supermarket brands and words use their established Indian pronunciations rather
    // than a mechanical letter-by-letter conversion.
    private static readonly Dictionary<string, string> TamilProductWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Lays"] = "லேஸ்", ["Cadbury"] = "கேட்பரி", ["Dairy"] = "டெய்ரி", ["Milk"] = "மில்க்",
        ["Parle-G"] = "பார்லே-ஜி", ["Parle"] = "பார்லே", ["Gold"] = "கோல்ட்", ["Biscuit"] = "பிஸ்கட்",
        ["Family"] = "ஃபேமிலி", ["Pack"] = "பேக்", ["Med"] = "மெட்", ["mix"] = "மிக்ஸ்",
        ["mixture"] = "மிக்சர்", ["gathiya"] = "காதியா", ["thika"] = "தீகா"
    };

    private static readonly Dictionary<string, string> HindiProductWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Lays"] = "लेज", ["Cadbury"] = "कैडबरी", ["Dairy"] = "डेयरी", ["Milk"] = "मिल्क",
        ["Parle-G"] = "पारले-जी", ["Parle"] = "पारले", ["Gold"] = "गोल्ड", ["Biscuit"] = "बिस्कुट",
        ["Family"] = "फैमिली", ["Pack"] = "पैक"
    };
}
