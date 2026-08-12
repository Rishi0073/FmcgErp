using System.Globalization;
using QRCoder;

namespace FmcgErp.Printing;

/// <summary>
/// What a bill needs in order to carry a scan-to-pay QR. Null anywhere a bill should not carry
/// one — nothing owed, no UPI ID configured, or the cashier unticked it for this print.
/// </summary>
/// <param name="UpiId">The shop's VPA, printed under the QR so it can be paid by hand too.</param>
/// <param name="Amount">The sum still owed, which is what the QR encodes.</param>
public sealed record UpiQrDetails(string UpiId, string PayeeName, decimal Amount, string? Note = null)
{
    public string Link => UpiQr.BuildLink(UpiId, PayeeName, Amount, Note);
}

/// <summary>
/// Builds the standard UPI intent link and renders it as a QR.
///
/// The single definition of the link format: the payment screen's on-screen QR and the one
/// printed on the bill must encode the same thing, or a customer could be shown two different
/// codes for one payment.
/// </summary>
public static class UpiQr
{
    /// <summary>
    /// The "upi://pay?…" intent every UPI app resolves into a ready-to-pay screen. The amount is
    /// baked in, so the customer has nothing to type and cannot mistype it.
    /// </summary>
    public static string BuildLink(string upiId, string payeeName, decimal amount, string? note = null)
    {
        // Invariant culture: a machine set to a comma decimal separator would otherwise write
        // "am=1234,50", which UPI apps read as a truncated or invalid amount.
        var amountText = amount.ToString("0.00", CultureInfo.InvariantCulture);

        var link = "upi://pay" +
                   $"?pa={Uri.EscapeDataString(upiId)}" +
                   $"&pn={Uri.EscapeDataString(payeeName)}" +
                   $"&am={amountText}" +
                   "&cu=INR";

        if (!string.IsNullOrWhiteSpace(note))
            link += $"&tn={Uri.EscapeDataString(note)}";

        return link;
    }

    /// <summary>The QR as a square grid of modules, true where the module is dark.</summary>
    public static bool[,] Matrix(string link)
    {
        using var generator = new QRCodeGenerator();

        // Level M survives the smudging and banding a cheap thermal head produces, without
        // inflating the symbol the way Q or H would.
        using var data = generator.CreateQrCode(link, QRCodeGenerator.ECCLevel.M);

        var rows = data.ModuleMatrix.Count;
        var matrix = new bool[rows, rows];

        for (var y = 0; y < rows; y++)
        for (var x = 0; x < rows; x++)
            matrix[y, x] = data.ModuleMatrix[y][x];

        return matrix;
    }

    /// <summary>PNG bytes, for the A4 invoice and the on-screen payment dialog.</summary>
    public static byte[] Png(string link, int pixelsPerModule = 20)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(link, QRCodeGenerator.ECCLevel.M);

        // The pure-managed renderer: no System.Drawing surface needed just to get PNG bytes.
        return new PngByteQRCode(data).GetGraphic(pixelsPerModule);
    }
}
