using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using FmcgErp.Domain;

namespace FmcgErp.Desktop.Services;

public static class OnlineTransliterationService
{
    private static readonly HttpClient HttpClient = new();

    static OnlineTransliterationService()
    {
        HttpClient.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
    }

    public static async Task<string> TransliterateAsync(string englishText, DisplayLanguage language)
    {
        if (string.IsNullOrWhiteSpace(englishText) || language == DisplayLanguage.English)
            return englishText;

        string langCode = language == DisplayLanguage.Tamil ? "ta" : "hi";
        string url = $"https://inputtools.google.com/request?text={Uri.EscapeDataString(englishText)}&itc={langCode}-t-i0-und&num=1&cp=0&cs=1&ie=utf-8&oe=utf-8&app=demopage";

        int maxRetries = 3;
        for (int i = 0; i < maxRetries; i++)
        {
            try
            {
                var response = await HttpClient.GetStringAsync(url);
                using var doc = JsonDocument.Parse(response);
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 1)
                {
                    var status = root[0].GetString();
                    if (status == "SUCCESS")
                    {
                        var results = root[1];
                        if (results.ValueKind == JsonValueKind.Array && results.GetArrayLength() > 0)
                        {
                            var sb = new System.Text.StringBuilder();
                            bool anyValid = false;
                            for (int j = 0; j < results.GetArrayLength(); j++)
                            {
                                var match = results[j];
                                if (match.ValueKind == JsonValueKind.Array && match.GetArrayLength() > 1)
                                {
                                    var candidates = match[1];
                                    if (candidates.ValueKind == JsonValueKind.Array && candidates.GetArrayLength() > 0)
                                    {
                                        if (anyValid) sb.Append(" ");
                                        sb.Append(candidates[0].GetString());
                                        anyValid = true;
                                    }
                                }
                            }
                            if (anyValid)
                            {
                                return sb.ToString();
                            }
                        }
                    }
                }
                break; // If we get here but couldn't parse, it's not a network error, stop retrying
            }
            catch (Exception ex)
            {
                if (i == maxRetries - 1)
                {
                    Serilog.Log.Error(ex, "Online transliteration failed for '{Text}' to {Lang}", englishText, language);
                }
                else
                {
                    await Task.Delay(500 * (i + 1)); // Exponential backoff
                }
            }
        }

        return englishText; // Fallback after all retries fail
    }
}
