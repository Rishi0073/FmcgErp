using System.Text;

namespace FmcgErp.Core.Catalog;

/// <summary>
/// Builds the normalised key stored on <c>Product.SearchKey</c>. Collapsing case, punctuation
/// and spacing means "Lay's Magic Masala 52g" is found by typing "lays magic" or "laysmagic",
/// and the comparison stays a plain indexed LIKE rather than a per-row function call.
/// </summary>
public static class SearchKeys
{
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";

        var sb = new StringBuilder(text.Length);
        var lastWasSpace = true;

        foreach (var ch in text.Trim())
        {
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(char.ToUpperInvariant(ch));
                lastWasSpace = false;
            }
            else if (!lastWasSpace)
            {
                sb.Append(' ');
                lastWasSpace = true;
            }
        }

        return sb.ToString().TrimEnd();
    }

    /// <summary>Strips spaces too, so a run-together query still matches.</summary>
    public static string Compact(string? text) => Normalize(text).Replace(" ", "");
}
