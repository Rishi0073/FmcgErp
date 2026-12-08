using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FmcgErp.Companion.Services;

public sealed record MobileAiEndpoint(string BaseUrl, string ApiKey, string Model);

public sealed record MobileOrderLineDraft(
    string Text, decimal Quantity, int? ProductId, IReadOnlyList<int> Alternatives, double Confidence, string? Name = null);

public sealed record MobileOrderAnalysis(
    IReadOnlyList<MobileOrderLineDraft> Lines, string? CustomerName, string? CustomerPhone);

public sealed class MobileAiException : Exception
{
    public MobileAiException(string message) : base(message) { }
}

public class MobileAiOrderService
{
    private const int MaxCatalogLines = 200;
    private readonly HttpClient _http;

    public MobileAiOrderService() : this(new HttpClient { Timeout = TimeSpan.FromSeconds(60) }) { }
    public MobileAiOrderService(HttpClient http) => _http = http;

    public async Task<MobileOrderAnalysis> AnalyseAsync(
        MobileAiEndpoint endpoint, string message, IReadOnlyList<MobileProductItem> catalog,
        CancellationToken ct = default)
    {
        if (!Uri.TryCreate(endpoint.BaseUrl?.Trim(), UriKind.Absolute, out var baseUri)
            || (baseUri.Scheme != Uri.UriSchemeHttps && baseUri.Scheme != Uri.UriSchemeHttp))
            throw new MobileAiException("The AI address is not valid. Enter it like https://openrouter.ai/api/v1");
        if (string.IsNullOrWhiteSpace(endpoint.ApiKey)) throw new MobileAiException("Enter the AI key first in AI Settings.");
        if (string.IsNullOrWhiteSpace(endpoint.Model)) throw new MobileAiException("Enter the AI model name first (e.g. meta-llama/llama-3.2-3b-instruct:free or gpt-4o-mini).");

        var body = JsonSerializer.Serialize(new
        {
            model = endpoint.Model.Trim(),
            temperature = 0,
            messages = new object[]
            {
                new { role = "system", content = SystemPrompt(catalog) },
                new { role = "user", content = message },
            },
        });

        using var request = new HttpRequestMessage(
            HttpMethod.Post, baseUri.ToString().TrimEnd('/') + "/chat/completions")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", endpoint.ApiKey.Trim());

        if (baseUri.Host.Contains("openrouter.ai", StringComparison.OrdinalIgnoreCase))
        {
            request.Headers.TryAddWithoutValidation("HTTP-Referer", "https://fmcgerp.local");
            request.Headers.TryAddWithoutValidation("X-Title", "FMCG ERP Sobisco Companion");
        }

        HttpResponseMessage response;
        string reply = "";
        try
        {
            response = await _http.SendAsync(request, ct);
            reply = await response.Content.ReadAsStringAsync(ct);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new MobileAiException("The AI service took too long to answer. Try again.");
        }
        catch (HttpRequestException ex)
        {
            throw new MobileAiException("Could not reach the AI service: " + ex.Message);
        }

        using (response)
        {
            if (response.IsSuccessStatusCode)
                return Parse(reply, catalog);

            throw new MobileAiException($"AI call failed ({(int)response.StatusCode} {response.ReasonPhrase}):\n{reply}");
        }
    }

    private static string SystemPrompt(IReadOnlyList<MobileProductItem> catalog)
    {
        var sb = new StringBuilder();
        sb.AppendLine(
            "You are an expert FMCG billing clerk at a Sobisco distributor. Read the customer's order message " +
            "(which might be written in casual English, Hinglish, Tamil, or SMS shorthand) and map every line to " +
            "the distributor's product catalog. Match items even if misspelled (e.g., 'elachi toast' -> 'ElaichiToast 10/-', " +
            "'swiss roll' -> 'CakeSwisrol cho&van 10/-', 'blackjak' -> 'Black Jack 5/-', 'sweet salt' -> 'Sweet & Salt', " +
            "'marie' -> 'MARIE 5/-', 'noodles' -> 'YumInst.Noodles5/-'). " +
            "Identify quantities: e.g. '10' -> qty 10, '2 box' -> qty 2. " +
            "If uncertain between two products, choose your best pick and lower confidence. If nothing in the catalog matches, productId is null. " +
            "Only use ids that appear in the catalog. " +
            "Also read who the order is from: customer/shop name and phone number. " +
            "Reply with ONLY valid JSON and nothing else: " +
            "{\"customer\":{\"name\":null,\"phone\":null},\"lines\":[{\"text\":\"customer line words\",\"name\":\"item name\",\"qty\":1,\"productId\":123,\"alternatives\":[],\"confidence\":0.9}]}");
        sb.AppendLine("Catalog (id|code|name|rate):");

        foreach (var p in catalog.Take(MaxCatalogLines))
        {
            sb.Append(p.Id).Append('|').Append(p.Code).Append('|').Append(p.Name).Append('|').Append(p.WholesalePrice.ToString("0.##", CultureInfo.InvariantCulture));
            sb.AppendLine();
        }
        return sb.ToString();
    }

    public static MobileOrderAnalysis Parse(string apiReply, IReadOnlyList<MobileProductItem> catalog)
    {
        try
        {
            using var outer = JsonDocument.Parse(apiReply);
            var content = outer.RootElement.GetProperty("choices")[0]
                .GetProperty("message").GetProperty("content").GetString() ?? "";

            var start = content.IndexOf('{');
            var end = content.LastIndexOf('}');
            if (start < 0 || end <= start) throw new MobileAiException("The AI did not send an order format I could read.");

            using var inner = JsonDocument.Parse(content[start..(end + 1)]);
            var valid = catalog.Select(p => p.Id).ToHashSet();
            var lines = new List<MobileOrderLineDraft>();

            if (inner.RootElement.TryGetProperty("lines", out var linesProp) && linesProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in linesProp.EnumerateArray())
                {
                    var text = item.TryGetProperty("text", out var t) ? t.GetString() ?? "" : "";
                    var qty = item.TryGetProperty("qty", out var q) ? ReadNumber(q) : 1m;
                    if (qty <= 0m) qty = 1m;

                    int? id = item.TryGetProperty("productId", out var pid) && pid.ValueKind == JsonValueKind.Number
                              && valid.Contains(pid.GetInt32()) ? pid.GetInt32() : null;

                    var alternatives = new List<int>();
                    if (item.TryGetProperty("alternatives", out var alts) && alts.ValueKind == JsonValueKind.Array)
                        foreach (var a in alts.EnumerateArray())
                            if (a.ValueKind == JsonValueKind.Number && valid.Contains(a.GetInt32())
                                && a.GetInt32() != id && !alternatives.Contains(a.GetInt32()) && alternatives.Count < 3)
                                alternatives.Add(a.GetInt32());

                    var confidence = item.TryGetProperty("confidence", out var c) ? (double)ReadNumber(c) : 0.7;
                    var itemName = CleanName(item.TryGetProperty("name", out var nm) ? ReadText(nm) : null);
                    lines.Add(new MobileOrderLineDraft(text, qty, id, alternatives, Math.Clamp(confidence, 0, 1), itemName));
                }
            }

            string? shop = null, phone = null;
            if (inner.RootElement.TryGetProperty("customer", out var cust) && cust.ValueKind == JsonValueKind.Object)
            {
                shop = CleanName(cust.TryGetProperty("name", out var n) ? ReadText(n) : null);
                phone = CleanPhone(cust.TryGetProperty("phone", out var ph) ? ReadText(ph) : null);
            }
            return new MobileOrderAnalysis(lines, shop, phone);
        }
        catch (MobileAiException) { throw; }
        catch (Exception ex)
        {
            throw new MobileAiException("Could not understand AI response: " + ex.Message);
        }
    }

    private static string? ReadText(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.String => e.GetString(),
        JsonValueKind.Number => e.GetRawText(),
        _ => null,
    };

    private static string? CleanName(string? s)
    {
        s = s?.Trim();
        return string.IsNullOrEmpty(s) || s.Length > 100 || s.Equals("null", StringComparison.OrdinalIgnoreCase) ? null : s;
    }

    private static string? CleanPhone(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var digits = new string(s.Where(char.IsDigit).ToArray());
        if (digits.Length < 10) return null;
        return (s.TrimStart().StartsWith('+') ? "+" : "") + digits;
    }

    private static decimal ReadNumber(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Number => e.GetDecimal(),
        JsonValueKind.String when decimal.TryParse(e.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var d) => d,
        _ => 1m
    };
}
