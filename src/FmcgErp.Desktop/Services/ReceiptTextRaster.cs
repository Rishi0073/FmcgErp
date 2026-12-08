using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FmcgErp.Printing;
using Serilog;

namespace FmcgErp.Desktop.Services;

/// <summary>
/// Draws receipt lines as bitmaps using WPF's text stack, so Hindi and Tamil can be printed on a
/// thermal printer at all.
///
/// A thermal head speaks code pages and none of them contain Devanagari or Tamil, so those lines
/// have to go to the printer as images. WPF is the right renderer for the job because it is already
/// the one drawing these scripts on screen: it shapes Devanagari conjuncts and reorders Tamil
/// vowel signs correctly, which naive glyph-per-character drawing does not.
///
/// The typeface is Windows' own <b>Nirmala UI</b>, which covers both scripts and ships with every
/// Windows install — so this adds nothing to the installer, which is the whole point of
/// <c>docs/adr/0002-built-in-offline-language-packs.md</c>.
/// </summary>
public sealed class ReceiptTextRaster : IReceiptTextRaster
{
    /// <summary>
    /// Nirmala UI first, Segoe UI behind it so a machine somehow missing the Indic font still
    /// prints its Latin text rather than nothing.
    /// </summary>
    private static readonly FontFamily Family = new("Nirmala UI, Segoe UI");

    /// <summary>
    /// Em size in dots. A Font A character cell is 12 x 24 dots on a 203 dpi head, and these two
    /// figures put a rastered line at roughly that height and twice it — close enough that a mixed
    /// receipt does not look like two different documents. Indic scripts stack marks above and
    /// below the consonant, so the em is a little smaller than the cell to leave them room.
    /// </summary>
    private const double NormalEm = 19;
    private const double DoubleEm = 38;

    /// <summary>Keeps a right-aligned value from touching the label beside it.</summary>
    private const int GapDots = 10;

    /// <summary>
    /// How much ink a dot needs before the head fires. Deliberately below half: Tamil and
    /// Devanagari carry hair-thin marks that decide which vowel a word has, and a strict threshold
    /// drops them. On paper an over-inked stroke reads fine; a missing mark misspells the item.
    /// </summary>
    private const byte OnThreshold = 90;

    public ReceiptRaster? Render(ReceiptTextRequest request)
    {
        // RenderTargetBitmap needs a Dispatcher thread. Every print path composes the receipt on
        // the UI thread already — only the spooler write is pushed to the background — so this is
        // a fallback rather than the normal route.
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
            return dispatcher.Invoke(() => Draw(request));

        return Draw(request);
    }

    private static ReceiptRaster? Draw(ReceiptTextRequest request)
    {
        try
        {
            var em = request.DoubleSize ? DoubleEm : NormalEm;
            var typeface = new Typeface(
                Family, FontStyles.Normal,
                request.Bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal);

            // The value on the right is measured first, because what is left over is all the room
            // the label on the left gets.
            var right = string.IsNullOrEmpty(request.RightText)
                ? null
                : Text(request.RightText!, typeface, em, request.WidthDots, TextAlignment.Left);

            var leftWidth = right is null
                ? request.WidthDots
                : Math.Max(1, request.WidthDots - (int)Math.Ceiling(right.Width) - GapDots);

            // A paired line is a label and its amount at opposite edges, so it is never centred:
            // centring would pull the label away from the edge the eye scans down.
            var alignment = right is null && request.Centered
                ? TextAlignment.Center
                : TextAlignment.Left;

            var left = Text(request.Text, typeface, em, leftWidth, alignment);

            var height = (int)Math.Ceiling(Math.Max(left.Height, right?.Height ?? 0));
            if (height <= 0) return null;

            // GS v 0 sends whole bytes per row, so a height that is not a multiple of 8 costs
            // nothing — but rounding the width up to one keeps the packing loop honest.
            var width = request.WidthDots - (request.WidthDots % 8);
            if (width <= 0) return null;

            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawText(left, new Point(0, 0));

                if (right is not null)
                    dc.DrawText(right, new Point(width - right.Width, 0));
            }

            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);

            return new ReceiptRaster(width, height, ToDots(bitmap));
        }
        catch (Exception ex)
        {
            // A receipt that cannot be drawn must not stop a sale. Returning null sends the line
            // as characters instead, which at worst prints question marks.
            Log.Warning(ex, "Could not rasterise a receipt line");
            return null;
        }
    }

    private static FormattedText Text(
        string text, Typeface typeface, double em, int maxWidth, TextAlignment alignment)
    {
        // CultureInfo.InvariantCulture would be wrong for shaping, but the text is already in its
        // final form here — this only picks number and casing conventions, which the caller has
        // settled. What matters is the typeface and MaxTextWidth.
        var formatted = new FormattedText(
            text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, em,
            Brushes.Black, pixelsPerDip: 1.0)
        {
            MaxTextWidth = maxWidth,
            TextAlignment = alignment,
            Trimming = TextTrimming.None,
        };

        return formatted;
    }

    /// <summary>
    /// Flattens the rendered pixels to one bit per dot. The text is drawn black on nothing, so a
    /// pixel's alpha is exactly how much of the glyph covers it.
    /// </summary>
    private static bool[,] ToDots(RenderTargetBitmap bitmap)
    {
        var width = bitmap.PixelWidth;
        var height = bitmap.PixelHeight;
        var stride = width * 4;
        var pixels = new byte[stride * height];

        bitmap.CopyPixels(pixels, stride, 0);

        var dots = new bool[height, width];

        for (var y = 0; y < height; y++)
        {
            var row = y * stride;

            for (var x = 0; x < width; x++)
            {
                // Pbgra32: B, G, R, A. Alpha alone is the coverage of black-on-transparent text.
                dots[y, x] = pixels[row + (x * 4) + 3] >= OnThreshold;
            }
        }

        return dots;
    }
}
