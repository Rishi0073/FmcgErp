using FmcgErp.Printing;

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

/// <summary>
/// Delegates to <see cref="UpiQr"/> so the QR shown on the payment screen and the one printed on
/// the bill are generated from a single definition of the link format — two codes for one payment
/// would be worse than none.
/// </summary>
public sealed class UpiQrService : IUpiQrService
{
    public string BuildPaymentLink(
        string upiId, string payeeName, decimal amount, string? note = null) =>
        UpiQr.BuildLink(upiId, payeeName, amount, note);

    public byte[] BuildQrPng(string paymentLink) => UpiQr.Png(paymentLink);
}
