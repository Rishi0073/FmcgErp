using System.Text.RegularExpressions;

namespace FmcgErp.Core.Orders;

/// <summary>
/// One shop's order extracted from a combined multi-shop message (e.g. from WhatsApp).
/// </summary>
public sealed record ExtractedShopOrder(
    string? CustomerName,
    string? CustomerPhone,
    string Text,
    int EstimatedItemCount);

/// <summary>
/// Splits a single pasted text containing orders for multiple shops (e.g. 5, 10, 20 shops)
/// into individual shop orders.
/// </summary>
public static class MultiOrderSplitter
{
    // Matches common shop numbering: "1.", "1)", "1 -", "#1", "Order 1:", "Shop 1 -", etc.
    private static readonly Regex NumberedHeaderRegex = new(
        @"^\s*(?:(?:Order|Shop|Dukan|Party|No\.?|#)\s*)?(\d{1,3})[\.\)\:\-]\s*(.+)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // Matches explicit keyword prefix: "Party: ...", "Shop: ...", "Customer: ...", "Dukan: ..."
    private static readonly Regex PrefixHeaderRegex = new(
        @"^\s*(?:Party|Shop|Customer|Dukan|Client|Store|To|Name)\s*[\:\-]\s*(.+)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // Matches WhatsApp bold header: "*Laxmi Store*" or "*Laxmi Store - 9820112233*"
    private static readonly Regex BoldHeaderRegex = new(
        @"^\s*\*([^*]{3,80})\*\s*[\:\-]?\s*(.*)$",
        RegexOptions.Compiled);

    // Matches horizontal rule separator: "---", "===", "___", "***"
    private static readonly Regex SeparatorRegex = new(
        @"^\s*[-=_*~]{3,}\s*$",
        RegexOptions.Compiled);

    // Matches 10 to 12 digit phone numbers (e.g. Indian mobile numbers starting with 6-9, or with +91)
    private static readonly Regex PhoneRegex = new(
        @"(?:\+?91[\s\-]?)?[6-9]\d{9}",
        RegexOptions.Compiled);

    // Keywords that strongly hint a line is a shop/business name
    private static readonly string[] ShopKeywords = new[]
    {
        "store", "stores", "kirana", "provision", "provisions", "traders", "mart",
        "supermarket", "general", "agencies", "agency", "enterprises", "enterprise",
        "depot", "medical", "bakery", "hotel", "restaurant", "corner", "bhandar",
        "bros", "brothers", "shop", "dukan", "center", "centre", "bazaar", "bazar"
    };

    /// <summary>
    /// Splits a message into individual shop orders. If only one shop order is detected,
    /// returns a single item containing the original text.
    /// </summary>
    public static IReadOnlyList<ExtractedShopOrder> Split(string? rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText))
            return Array.Empty<ExtractedShopOrder>();

        var normalized = rawText.Replace("\r\n", "\n").Replace('\r', '\n');
        var rawLines = normalized.Split('\n');

        // Clean out WhatsApp forwarded header line if at start
        var lines = new List<string>(rawLines.Length);
        foreach (var l in rawLines)
        {
            var trimmed = l.Trim();
            // Skip forwarded header notices like "Forwarded", "[16/10, 10:00] ...: "
            if (trimmed.Equals("Forwarded", StringComparison.OrdinalIgnoreCase)
                || trimmed.Equals("Forwarded message", StringComparison.OrdinalIgnoreCase))
                continue;
            if (trimmed.StartsWith("[") && trimmed.Contains("]") && trimmed.Contains(": ") && trimmed.Length < 60)
                continue;
            lines.Add(l);
        }

        if (lines.Count == 0)
            return Array.Empty<ExtractedShopOrder>();

        // Find boundary indices where a new shop begins
        var boundaries = DetectBoundaries(lines);

        // If no multi-shop boundaries or only 1 found, return whole text as single order
        if (boundaries.Count <= 1)
        {
            var (name, phone) = ExtractNameAndPhone(lines[0]);
            var count = CountItems(lines);
            return new[] { new ExtractedShopOrder(name, phone, rawText.Trim(), count) };
        }

        // Build individual shop orders from detected boundaries
        var result = new List<ExtractedShopOrder>(boundaries.Count);
        for (int i = 0; i < boundaries.Count; i++)
        {
            int start = boundaries[i];
            int end = (i + 1 < boundaries.Count) ? boundaries[i + 1] : lines.Count;

            var sectionLines = lines.Skip(start).Take(end - start).ToList();
            while (sectionLines.Count > 0 && string.IsNullOrWhiteSpace(sectionLines[^1]))
                sectionLines.RemoveAt(sectionLines.Count - 1);

            if (sectionLines.Count == 0) continue;

            // Extract shop name & phone from header or first few lines of the section
            var (name, phone) = ExtractFromSection(sectionLines);
            var sectionText = string.Join("\n", sectionLines).Trim();
            var itemCount = CountItems(sectionLines);

            result.Add(new ExtractedShopOrder(name, phone, sectionText, itemCount));
        }

        return result.Count > 0 ? result : new[] { new ExtractedShopOrder(null, null, rawText.Trim(), 1) };
    }

    private static List<int> DetectBoundaries(List<string> lines)
    {
        // 1. Check for separator lines (---, ===)
        var sepBoundaries = DetectSeparatorBoundaries(lines);
        if (sepBoundaries.Count >= 2) return sepBoundaries;

        // 2. Check for numbered headers (1., 2., 3., ...)
        var numBoundaries = DetectNumberedBoundaries(lines);
        if (numBoundaries.Count >= 2) return numBoundaries;

        // 3. Check for explicit prefix headers ("Party: ...", "Shop: ...")
        var prefixBoundaries = DetectPrefixBoundaries(lines);
        if (prefixBoundaries.Count >= 2) return prefixBoundaries;

        // 4. Check for bold headers ("*Shop Name*")
        var boldBoundaries = DetectBoldBoundaries(lines);
        if (boldBoundaries.Count >= 2) return boldBoundaries;

        // 5. Check for double blank lines separating blocks with shop keywords/phones
        var blankBoundaries = DetectBlankSeparatedShopBoundaries(lines);
        if (blankBoundaries.Count >= 2) return blankBoundaries;

        return new List<int>();
    }

    private static List<int> DetectSeparatorBoundaries(List<string> lines)
    {
        var boundaries = new List<int>();
        int firstContent = -1;
        for (int i = 0; i < lines.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i])) continue;
            if (firstContent == -1 && !SeparatorRegex.IsMatch(lines[i]))
            {
                firstContent = i;
                boundaries.Add(i);
            }

            if (SeparatorRegex.IsMatch(lines[i]))
            {
                // Next non-empty line is a new shop boundary
                int next = i + 1;
                while (next < lines.Count && string.IsNullOrWhiteSpace(lines[next])) next++;
                if (next < lines.Count && !SeparatorRegex.IsMatch(lines[next]))
                {
                    boundaries.Add(next);
                    i = next;
                }
            }
        }
        return boundaries;
    }

    private static List<int> DetectNumberedBoundaries(List<string> lines)
    {
        var potential = new List<(int Index, int Number, string HeaderText)>();
        for (int i = 0; i < lines.Count; i++)
        {
            var trimmed = lines[i].Trim();
            if (string.IsNullOrEmpty(trimmed)) continue;

            var m = NumberedHeaderRegex.Match(trimmed);
            if (m.Success && int.TryParse(m.Groups[1].Value, out var num))
            {
                potential.Add((i, num, m.Groups[2].Value.Trim()));
            }
        }

        if (potential.Count < 2) return new List<int>();

        // Check sequential ordering (e.g. 1, 2, 3...)
        bool isSequential = true;
        for (int i = 1; i < potential.Count; i++)
        {
            if (potential[i].Number != potential[i - 1].Number + 1 && potential[i].Number <= potential[i - 1].Number)
            {
                isSequential = false;
                break;
            }
        }

        // Differentiate: Are these numbered SHOPS, or a numbered list of ITEMS in a single order?
        // In a list of items: almost every line is "1. Item Qty", "2. Item Qty" with 0 intervening lines.
        // In a list of shops: there are typically multiple lines of items under each number,
        // OR the rest text contains shop keywords, location, or phone numbers.
        int linesBetweenCount = 0;
        int shopKeywordCount = 0;
        for (int i = 0; i < potential.Count; i++)
        {
            int nextIdx = (i + 1 < potential.Count) ? potential[i + 1].Index : lines.Count;
            int gap = nextIdx - potential[i].Index - 1;
            if (gap > 0) linesBetweenCount++;
            if (ContainsShopKeywordOrPhone(potential[i].HeaderText)) shopKeywordCount++;
        }

        // If no intervening lines and no shop keywords anywhere, this is a numbered item list, not multiple shops!
        if (linesBetweenCount == 0 && shopKeywordCount == 0)
            return new List<int>();

        if (isSequential || linesBetweenCount >= potential.Count / 2 || shopKeywordCount > 0)
        {
            return potential.Select(p => p.Index).ToList();
        }

        return new List<int>();
    }

    private static List<int> DetectPrefixBoundaries(List<string> lines)
    {
        var boundaries = new List<int>();
        for (int i = 0; i < lines.Count; i++)
        {
            var trimmed = lines[i].Trim();
            if (PrefixHeaderRegex.IsMatch(trimmed))
            {
                boundaries.Add(i);
            }
        }
        return boundaries;
    }

    private static List<int> DetectBoldBoundaries(List<string> lines)
    {
        var boundaries = new List<int>();
        for (int i = 0; i < lines.Count; i++)
        {
            var trimmed = lines[i].Trim();
            if (BoldHeaderRegex.IsMatch(trimmed))
            {
                // Ensure there is at least one other line in the section
                boundaries.Add(i);
            }
        }
        return boundaries;
    }

    private static List<int> DetectBlankSeparatedShopBoundaries(List<string> lines)
    {
        var blocks = new List<int>();
        bool inBlank = true;
        for (int i = 0; i < lines.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i]))
            {
                inBlank = true;
            }
            else if (inBlank)
            {
                blocks.Add(i);
                inBlank = false;
            }
        }

        if (blocks.Count < 2) return new List<int>();

        // Check if blocks have shop indicators
        int matchingBlocks = 0;
        foreach (var b in blocks)
        {
            if (ContainsShopKeywordOrPhone(lines[b])) matchingBlocks++;
        }

        return matchingBlocks >= 2 ? blocks : new List<int>();
    }

    private static bool ContainsShopKeywordOrPhone(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (PhoneRegex.IsMatch(text)) return true;

        var lower = text.ToLowerInvariant();
        foreach (var kw in ShopKeywords)
        {
            if (lower.Contains(kw)) return true;
        }
        return false;
    }

    private static (string? Name, string? Phone) ExtractFromSection(List<string> sectionLines)
    {
        string? name = null;
        string? phone = null;

        // Try header line first
        var header = sectionLines[0].Trim();
        var (hName, hPhone) = ExtractNameAndPhone(header);
        name = hName;
        phone = hPhone;

        // If phone wasn't in header, look in the first 3 lines
        if (phone is null)
        {
            for (int i = 1; i < Math.Min(3, sectionLines.Count); i++)
            {
                var match = PhoneRegex.Match(sectionLines[i]);
                if (match.Success)
                {
                    phone = CleanPhone(match.Value);
                    break;
                }
            }
        }

        return (name, phone);
    }

    public static (string? Name, string? Phone) ExtractNameAndPhone(string headerLine)
    {
        var trimmed = headerLine.Trim();
        if (string.IsNullOrEmpty(trimmed)) return (null, null);

        // Extract phone if present
        string? phone = null;
        var phoneMatch = PhoneRegex.Match(trimmed);
        if (phoneMatch.Success)
        {
            phone = CleanPhone(phoneMatch.Value);
        }

        // Clean name
        var clean = trimmed;

        // 1. Remove phone string from name
        if (phoneMatch.Success)
        {
            clean = clean.Remove(phoneMatch.Index, phoneMatch.Length);
        }

        // 2. Strip leading numbers like "1.", "1)", "#1", "Order 1:"
        var numMatch = NumberedHeaderRegex.Match(clean);
        if (numMatch.Success)
        {
            clean = numMatch.Groups[2].Value;
        }

        // 3. Strip prefix like "Party:", "Shop:", "Customer:"
        var prefixMatch = PrefixHeaderRegex.Match(clean);
        if (prefixMatch.Success)
        {
            clean = prefixMatch.Groups[1].Value;
        }

        // 4. Strip bold markers '*'
        clean = clean.Replace("*", "");

        // 5. Clean up surrounding punctuation like '-', ':', '(', ')'
        clean = clean.Trim(' ', '\t', '-', ':', ',', '|', '(', ')');

        string? finalName = clean.Length > 0 && !clean.Equals("null", StringComparison.OrdinalIgnoreCase)
            ? clean
            : null;

        return (finalName, phone);
    }

    private static string? CleanPhone(string raw)
    {
        var digits = new string(raw.Where(char.IsDigit).ToArray());
        if (digits.Length == 12 && digits.StartsWith("91"))
            digits = digits[2..]; // normalize Indian country code
        if (digits.Length == 10)
            return digits;
        return raw.Trim();
    }

    private static int CountItems(IEnumerable<string> lines)
    {
        int count = 0;
        bool isFirst = true;
        foreach (var l in lines)
        {
            if (isFirst) { isFirst = false; continue; } // skip header line
            var t = l.Trim();
            if (!string.IsNullOrEmpty(t) && !SeparatorRegex.IsMatch(t))
                count++;
        }
        return Math.Max(1, count);
    }
}
