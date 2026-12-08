using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using FmcgErp.Core.Catalog;

namespace FmcgErp.Core.Ai;

/// <summary>Where to send the request. Any OpenAI-compatible /chat/completions endpoint works.</summary>
public sealed record AiEndpoint(string BaseUrl, string ApiKey, string Model);

/// <summary>One thing the customer asked for, and the AI's best guess at which product it is.</summary>
public sealed record OrderLineDraft(
    string Text, decimal Quantity, int? ProductId, IReadOnlyList<int> Alternatives, double Confidence, string? Name = null);

/// <summary>What the AI read from a message: the lines, and who it is from when the message says so.</summary>
public sealed record OrderAnalysis(
    IReadOnlyList<OrderLineDraft> Lines, string? CustomerName, string? CustomerPhone);

/// <summary>A failure worth showing to the shopkeeper as-is (wrong key, no network, bad reply).</summary>
public sealed class AiException : Exception
{
    public AiException(string message) : base(message) { }
}

public interface IOrderChatService
{
    /// <summary>
    /// Reads a pasted order message (English, Hindi, Tamil or a mix) and proposes bill lines
    /// from <paramref name="catalog"/>. Nothing is added anywhere — the caller shows the proposal
    /// for the shopkeeper to confirm.
    /// </summary>
    Task<OrderAnalysis> AnalyseAsync(
        AiEndpoint endpoint, string message, IReadOnlyList<ProductLookup> catalog,
        CancellationToken ct = default);
}

public class OrderChatService : IOrderChatService
{
    private const int MaxCatalogLines = 400;
    private readonly HttpClient _http;

    public OrderChatService() : this(new HttpClient { Timeout = TimeSpan.FromSeconds(180) }) { }
    public OrderChatService(HttpClient http) => _http = http;

    public async Task<OrderAnalysis> AnalyseAsync(
        AiEndpoint endpoint, string message, IReadOnlyList<ProductLookup> catalog,
        CancellationToken ct = default)
    {
        if (!Uri.TryCreate(endpoint.BaseUrl?.Trim(), UriKind.Absolute, out var baseUri)
            || (baseUri.Scheme != Uri.UriSchemeHttps && baseUri.Scheme != Uri.UriSchemeHttp))
            throw new AiException("The AI address is not valid. Enter it like https://kiraai.vn/api/v1");
        if (string.IsNullOrWhiteSpace(endpoint.ApiKey)) throw new AiException("Enter the AI key first.");
        if (string.IsNullOrWhiteSpace(endpoint.Model)) throw new AiException("Enter the AI model name first.");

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

        string reply = "";
        for (int attempt = 0; attempt < 3; attempt++)
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Post, baseUri.ToString().TrimEnd('/') + "/chat/completions")
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", endpoint.ApiKey.Trim());

            if (baseUri.Host.Contains("openrouter.ai", StringComparison.OrdinalIgnoreCase))
            {
                request.Headers.TryAddWithoutValidation("HTTP-Referer", "https://fmcgerp.local");
                request.Headers.TryAddWithoutValidation("X-Title", "FMCG ERP");
            }

            HttpResponseMessage response;
            try
            {
                response = await _http.SendAsync(request, ct);
                reply = await response.Content.ReadAsStringAsync(ct);
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new AiException("The AI service took too long to answer. Try again.");
            }
            catch (HttpRequestException ex)
            {
                throw new AiException("Could not reach the AI service. Check the internet. " + ex.Message);
            }

            using (response)
            {
                if (response.IsSuccessStatusCode)
                {
                    return Parse(reply, catalog);
                }

                if ((int)response.StatusCode == 429)
                {
                    if (attempt == 2)
                    {
                        var msg = ExtractErrorMessage(reply);
                        throw new AiException($"Rate limit reached on AI service (429): {msg}. Please wait a moment before trying again.");
                    }

                    // Respect Retry-After header or back off (3s, 6s)
                    var delay = TimeSpan.FromSeconds((attempt + 1) * 3);
                    if (response.Headers.RetryAfter?.Delta is { } delta && delta > TimeSpan.Zero && delta < TimeSpan.FromSeconds(30))
                    {
                        delay = delta;
                    }

                    await Task.Delay(delay, ct);
                    continue;
                }

                if ((int)response.StatusCode is 401 or 403)
                    throw new AiException("The AI service rejected the key. Check the key and try again.");

                var errorMessage = ExtractErrorMessage(reply);
                if ((int)response.StatusCode == 404 && baseUri.Host.Contains("openrouter.ai", StringComparison.OrdinalIgnoreCase) && !endpoint.Model.Contains('/'))
                {
                    throw new AiException(
                        $"Model '{endpoint.Model}' was not found. OpenRouter model names require the provider prefix (for example: apodex/{endpoint.Model}).");
                }

                throw new AiException(
                    $"The AI service returned {(int)response.StatusCode}: {errorMessage}");
            }
        }

        return Parse(reply, catalog);
    }

    private static string SystemPrompt(IReadOnlyList<ProductLookup> catalog)
    {
        var sb = new StringBuilder();
        sb.AppendLine(
            "You turn a customer's WhatsApp order message into bill lines for a shop. " +
            "The message may be English, Hindi, Tamil, or a mix (Hinglish/Tanglish), with shorthand, " +
            "and may list several items. Match each ordered item to ONE product from the catalog. " +
            "Quantity is the number the customer gives (use 1 if none). If you are not sure, still give " +
            "your best pick, up to 3 alternatives, and a lower confidence. If nothing in the catalog " +
            "plausibly matches, productId is null. Only use ids that appear in the catalog. " +
            "Also read who the order is from: if the message names the shop or customer, or gives a phone " +
            "number, return them; use null for anything the message does not say, never guess. " +
            "For every line, name is just the item as the customer spelled it, without the quantity or words " +
            "like box, packet or pcs. " +
            "Reply with ONLY this JSON and nothing else: " +
            "{\"customer\":{\"name\":null,\"phone\":null},\"lines\":[{\"text\":\"the customer's words\",\"name\":\"item name only\",\"qty\":1,\"productId\":123,\"alternatives\":[456],\"confidence\":0.9}]}");
        sb.AppendLine("Catalog, one product per line as id|name|tamil name|hindi name:");

        foreach (var p in catalog.Take(MaxCatalogLines))
        {
            sb.Append(p.Id).Append('|').Append(p.Name);
            if (!string.IsNullOrWhiteSpace(p.NameTamil)) sb.Append('|').Append(p.NameTamil);
            if (!string.IsNullOrWhiteSpace(p.NameHindi)) sb.Append('|').Append(p.NameHindi);
            sb.AppendLine();
        }
        return sb.ToString();
    }

    /// <summary>Reads the model's reply into lines, dropping any id that is not really in the catalog.</summary>
    internal static OrderAnalysis Parse(string apiReply, IReadOnlyList<ProductLookup> catalog)
    {
        try
        {
            using var outer = JsonDocument.Parse(apiReply);
            var content = outer.RootElement.GetProperty("choices")[0]
                .GetProperty("message").GetProperty("content").GetString() ?? "";

            var start = content.IndexOf('{');
            var end = content.LastIndexOf('}');
            if (start < 0 || end <= start) throw new AiException("The AI did not send an order I could read.");

            using var inner = JsonDocument.Parse(content[start..(end + 1)]);
            var valid = catalog.Select(p => p.Id).ToHashSet();
            var lines = new List<OrderLineDraft>();

            foreach (var item in inner.RootElement.GetProperty("lines").EnumerateArray())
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

                var confidence = item.TryGetProperty("confidence", out var c) ? (double)ReadNumber(c) : 0.5;
                var itemName = CleanName(item.TryGetProperty("name", out var nm) ? ReadText(nm) : null);
                lines.Add(new OrderLineDraft(text, qty, id, alternatives, Math.Clamp(confidence, 0, 1), itemName));
            }

            string? shop = null, phone = null;
            if (inner.RootElement.TryGetProperty("customer", out var cust) && cust.ValueKind == JsonValueKind.Object)
            {
                shop = CleanName(cust.TryGetProperty("name", out var n) ? ReadText(n) : null);
                phone = CleanPhone(cust.TryGetProperty("phone", out var ph) ? ReadText(ph) : null);
            }
            return new OrderAnalysis(lines, shop, phone);
        }
        catch (AiException) { throw; }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException
                                       or IndexOutOfRangeException or FormatException)
        {
            throw new AiException("The AI sent a reply I could not understand. Try again.");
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

    /// <summary>Keeps digits (and a leading +); anything that is not a plausible phone number is dropped.</summary>
    private static string? CleanPhone(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var digits = new string(s.Where(char.IsDigit).ToArray());
        if (digits.Length < 10 || digits.Length > 13) return null;
        return (s.TrimStart().StartsWith('+') ? "+" : "") + digits;
    }

    private static decimal ReadNumber(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Number => e.GetDecimal(),
        JsonValueKind.String when decimal.TryParse(e.GetString(), NumberStyles.Number,
            CultureInfo.InvariantCulture, out var d) => d,
        _ => 1m,
    };

    private static string Shorten(string s) => s.Length <= 160 ? s : s[..160] + "…";

    private static string ExtractErrorMessage(string reply)
    {
        try
        {
            using var doc = JsonDocument.Parse(reply);
            if (doc.RootElement.TryGetProperty("error", out var errorEl))
            {
                if (errorEl.ValueKind == JsonValueKind.Object && errorEl.TryGetProperty("message", out var msgEl))
                {
                    return msgEl.GetString() ?? Shorten(reply);
                }
                if (errorEl.ValueKind == JsonValueKind.String)
                {
                    return errorEl.GetString() ?? Shorten(reply);
                }
            }
        }
        catch
        {
            // fallback if not json
        }
        return Shorten(reply);
    }
}
