using System.Globalization;
using System.Text.RegularExpressions;

namespace FmcgErp.Companion.Services;

public sealed record MobileProductItem(
    int Id,
    string Code,
    string Name,
    string Barcode,
    decimal WholesalePrice,
    decimal RetailPrice,
    string Status);

public sealed record MobileExtractedOrder(
    string? CustomerName,
    string? CustomerPhone,
    string Text,
    int EstimatedItemCount);

public static class MobileMultiOrderSplitter
{
    private static readonly Regex NumberedHeaderRegex = new(
        @"^\s*(?:(?:Order|Shop|Dukan|Party|No\.?|#)\s*)?(\d{1,3})[\.\)\:\-]\s*(.+)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex PrefixHeaderRegex = new(
        @"^\s*(?:Party|Shop|Customer|Dukan|Client|Store|To|Name)\s*[\:\-]\s*(.+)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex BoldHeaderRegex = new(
        @"^\s*\*([^*]{3,80})\*\s*[\:\-]?\s*(.*)$",
        RegexOptions.Compiled);

    private static readonly Regex SeparatorRegex = new(
        @"^\s*[-=_*~]{3,}\s*$",
        RegexOptions.Compiled);

    private static readonly Regex PhoneRegex = new(
        @"(?:\+?91[\s\-]?)?[6-9]\d{9}",
        RegexOptions.Compiled);

    private static readonly string[] ShopKeywords = new[]
    {
        "store", "stores", "kirana", "provision", "provisions", "traders", "mart",
        "supermarket", "general", "agencies", "agency", "enterprises", "enterprise",
        "depot", "medical", "bakery", "hotel", "restaurant", "corner", "bhandar",
        "bros", "brothers", "shop", "dukan", "center", "centre", "bazaar", "bazar", "stall"
    };

    public static IReadOnlyList<MobileExtractedOrder> Split(string? rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText))
            return Array.Empty<MobileExtractedOrder>();

        var normalized = rawText.Replace("\r\n", "\n").Replace('\r', '\n');
        var rawLines = normalized.Split('\n');

        var lines = new List<string>(rawLines.Length);
        foreach (var l in rawLines)
        {
            var trimmed = l.Trim();
            if (trimmed.StartsWith("Forwarded", StringComparison.OrdinalIgnoreCase) && trimmed.Length < 30)
                continue;
            lines.Add(l);
        }

        var headerIndices = new List<(int Index, string? Name, string? Phone)>();
        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i].Trim();
            if (string.IsNullOrEmpty(line)) continue;

            if (SeparatorRegex.IsMatch(line))
            {
                if (i + 1 < lines.Count && !string.IsNullOrWhiteSpace(lines[i + 1]))
                {
                    var next = lines[i + 1].Trim();
                    ExtractNameAndPhone(next, out var n, out var p);
                    headerIndices.Add((i, n, p));
                    continue;
                }
            }

            var numMatch = NumberedHeaderRegex.Match(line);
            if (numMatch.Success)
            {
                var content = numMatch.Groups[2].Value.Trim();
                ExtractNameAndPhone(content, out var name, out var phone);
                headerIndices.Add((i, name, phone));
                continue;
            }

            var preMatch = PrefixHeaderRegex.Match(line);
            if (preMatch.Success)
            {
                var content = preMatch.Groups[1].Value.Trim();
                ExtractNameAndPhone(content, out var name, out var phone);
                headerIndices.Add((i, name, phone));
                continue;
            }

            var boldMatch = BoldHeaderRegex.Match(line);
            if (boldMatch.Success)
            {
                var title = boldMatch.Groups[1].Value.Trim();
                var remainder = boldMatch.Groups[2].Value.Trim();
                ExtractNameAndPhone(string.IsNullOrEmpty(remainder) ? title : $"{title} {remainder}", out var name, out var phone);
                headerIndices.Add((i, name, phone));
                continue;
            }

            if (LooksLikeShopName(line) && i + 1 < lines.Count && LooksLikeItemLine(lines[i + 1]))
            {
                ExtractNameAndPhone(line, out var name, out var phone);
                headerIndices.Add((i, name, phone));
            }
        }

        var deduped = new List<(int Index, string? Name, string? Phone)>();
        foreach (var h in headerIndices)
        {
            if (deduped.Count == 0 || h.Index > deduped[^1].Index)
                deduped.Add(h);
        }

        if (deduped.Count <= 1)
        {
            ExtractNameAndPhone(lines.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l)) ?? "", out var singleName, out var singlePhone);
            return new[]
            {
                new MobileExtractedOrder(singleName, singlePhone, string.Join("\n", lines).Trim(), EstimateItemCount(lines))
            };
        }

        var results = new List<MobileExtractedOrder>(deduped.Count);
        for (int i = 0; i < deduped.Count; i++)
        {
            int start = deduped[i].Index;
            int end = (i + 1 < deduped.Count) ? deduped[i + 1].Index : lines.Count;

            var slice = lines.Skip(start).Take(end - start).ToList();
            while (slice.Count > 0 && (SeparatorRegex.IsMatch(slice[0].Trim()) || string.IsNullOrWhiteSpace(slice[0])))
                slice.RemoveAt(0);
            while (slice.Count > 0 && (SeparatorRegex.IsMatch(slice[^1].Trim()) || string.IsNullOrWhiteSpace(slice[^1])))
                slice.RemoveAt(slice.Count - 1);

            var chunkText = string.Join("\n", slice).Trim();
            if (string.IsNullOrWhiteSpace(chunkText)) continue;

            var name = deduped[i].Name;
            var phone = deduped[i].Phone;

            if (string.IsNullOrEmpty(phone))
            {
                var pm = PhoneRegex.Match(chunkText);
                if (pm.Success) phone = CleanPhone(pm.Value);
            }

            results.Add(new MobileExtractedOrder(name, phone, chunkText, EstimateItemCount(slice)));
        }

        return results.Count > 0 ? results : new[]
        {
            new MobileExtractedOrder(null, null, rawText.Trim(), EstimateItemCount(lines))
        };
    }

    private static bool LooksLikeShopName(string s)
    {
        var lower = s.ToLowerInvariant();
        return ShopKeywords.Any(k => lower.Contains(k));
    }

    private static bool LooksLikeItemLine(string s)
    {
        var t = s.Trim();
        if (string.IsNullOrEmpty(t)) return false;
        return Regex.IsMatch(t, @"\d+\s*(?:pkt|pcs|box|case|ctn|kg|gm|g|l|ml)?\b", RegexOptions.IgnoreCase)
            || t.Contains(':') || t.Contains('-') || t.Contains('=');
    }

    private static int EstimateItemCount(IEnumerable<string> lines)
    {
        int count = 0;
        foreach (var l in lines)
        {
            var t = l.Trim();
            if (string.IsNullOrEmpty(t) || SeparatorRegex.IsMatch(t)) continue;
            if (LooksLikeItemLine(t) && !LooksLikeShopName(t)) count++;
        }
        return Math.Max(1, count);
    }

    private static void ExtractNameAndPhone(string text, out string? name, out string? phone)
    {
        name = null;
        phone = null;
        if (string.IsNullOrWhiteSpace(text)) return;

        var pm = PhoneRegex.Match(text);
        if (pm.Success)
        {
            phone = CleanPhone(pm.Value);
            text = text.Replace(pm.Value, " ").Trim();
        }

        text = Regex.Replace(text, @"^[\d\.\)\:\-\*\s]+", "").Trim();
        text = text.Trim('*', '-', ':', ' ');
        if (text.Length >= 2 && !Regex.IsMatch(text, @"^\d+$"))
        {
            name = text;
        }
    }

    private static string? CleanPhone(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var digits = new string(s.Where(char.IsDigit).ToArray());
        if (digits.Length < 10) return null;
        return (s.TrimStart().StartsWith('+') ? "+" : "") + digits;
    }
}
