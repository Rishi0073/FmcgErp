namespace FmcgErp.Printing;

/// <summary>
/// One line of receipt text to be drawn as a bitmap.
/// </summary>
/// <param name="Text">
/// The line, or its left-hand part when <paramref name="RightText"/> is set.
/// </param>
/// <param name="RightText">
/// A value to sit flush against the right edge, e.g. an amount beside its label. Null draws
/// <paramref name="Text"/> alone.
/// </param>
/// <param name="WidthDots">
/// Printable dots across the head — 384 on a 58 mm roll, 576 on an 80 mm one. The renderer must
/// wrap to this and never exceed it.
/// </param>
public sealed record ReceiptTextRequest(
    string Text,
    string? RightText,
    bool Bold,
    bool DoubleSize,
    bool Centered,
    int WidthDots);

/// <summary>
/// A rendered line: one bool per dot, row-major, true where the head should fire.
/// </summary>
public sealed record ReceiptRaster(int WidthDots, int HeightDots, bool[,] Dots);

/// <summary>
/// Draws receipt text as a bitmap, for scripts the printer's own character set cannot represent.
///
/// A thermal printer speaks code pages, and no ESC/POS code page covers Devanagari or Tamil — the
/// bytes for "தமிழ்" simply arrive as question marks. The only way to put those scripts on the
/// paper is to send them as an image, which every printer that can print a logo can do.
///
/// Deliberately an interface rather than a concrete class: shaping Devanagari conjuncts and Tamil
/// correctly needs a real text stack, and the one this application already has is WPF's. Keeping it
/// behind this seam lets <see cref="ThermalReceiptBuilder"/> stay a plain library with no UI
/// dependency, and lets tests build receipts with no rasterizer at all — in which case the builder
/// behaves exactly as it did before rasters existed.
/// </summary>
public interface IReceiptTextRaster
{
    /// <summary>
    /// Renders one line, or returns null if it cannot be drawn — the caller then falls back to
    /// sending the text as characters, which is the best a text-only path can do.
    /// </summary>
    ReceiptRaster? Render(ReceiptTextRequest request);
}
