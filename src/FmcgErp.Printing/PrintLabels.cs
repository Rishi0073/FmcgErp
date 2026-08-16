using FmcgErp.Domain;

namespace FmcgErp.Printing;

/// <summary>
/// Wording shared by the thermal receipt and the A4 invoice, so a tender reads the same way
/// whichever of the two the customer is handed.
/// </summary>
internal static class PrintLabels
{
    public static string Payment(PaymentMode mode, Func<string, string> loc) => mode switch
    {
        PaymentMode.Upi => loc("Print_OnlineUpi"),
        PaymentMode.Credit => loc("Print_Credit"),
        PaymentMode.BankTransfer => loc("Print_Bank"),
        PaymentMode.Cash => loc("Print_Cash"),
        _ => mode.ToString(),
    };

    /// <summary>
    /// The "For &lt;shop&gt;" line above the signature. Templated because the shop's name does not
    /// sit in the same place in every language: English and Hindi put it after the word, Tamil
    /// before it.
    /// </summary>
    public static string ForCompany(string companyName, Func<string, string> loc)
    {
        var template = loc("Print_ForCompany");

        // A plain Replace rather than string.Format: a translation that has lost its placeholder
        // should print an awkward line, never throw halfway through rendering an invoice.
        return template.Contains("{0}")
            ? template.Replace("{0}", companyName)
            : $"{template} {companyName}";
    }
}
