using System.Globalization;
using QRCoder;

namespace FmcgErp.Desktop.Services;

/// <summary>
/// Builds a standard UPI deep link (the "upi://pay?..." intent every UPI app resolves into a
/// ready-to-pay screen) and renders it as a QR code. Nothing here talks to a bank — the app has
/// no way to know a payment actually landed, which is exactly why the cashier still has to press
/// "Payment Received" by hand.
/// </summary>
public interface IUpiQrService
{
    /// <summary>
    /// The exact amount is baked into the link itself, so the customer's app opens already
    /// filled in — there is nothing for them to mistype.
    /// </summary>
    string BuildPaymentLink(string upiId, string payeeName, decimal amount, string? note = null);

    /// <summary>PNG bytes for a QR code encoding the given payment link.</summary>
    byte[] BuildQrPng(string paymentLink);
}

public sealed class UpiQrService : IUpiQrService
{
    public string BuildPaymentLink(string upiId, string payeeName, decimal amount, string? note = null)
    {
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

    public byte[] BuildQrPng(string paymentLink)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(paymentLink, QRCodeGenerator.ECCLevel.M);

        // The pure-managed renderer: no System.Drawing surface needed just to get PNG bytes.
        var png = new PngByteQRCode(data);
        return png.GetGraphic(20);
    }
}
