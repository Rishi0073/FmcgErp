namespace FmcgErp.Printing;

/// <summary>
/// The English wording of every label the receipt and invoice builders print.
///
/// This is the printing library's own fallback, used whenever a caller supplies no translator. It
/// exists because the Hindi and Tamil wording lives in the desktop app's resource files, which this
/// project deliberately does not reference — so without a default of its own a bill built here would
/// come out reading <c>Print_Total</c> instead of <c>TOTAL</c>.
///
/// The desktop app overrides all of it by passing its own <c>loc</c> function. Where both define a
/// key the English text must agree, which
/// <c>PrintLabelsTests.EveryPrintDefaultMatchesTheEnglishResource</c> enforces.
/// </summary>
public static class PrintStrings
{
    /// <summary>Use as the <c>loc</c> argument to print in plain English.</summary>
    public static readonly Func<string, string> English = Get;

    /// <summary>Falls back to the key itself, so a label added in code but not here is obvious.</summary>
    public static string Get(string key) => Defaults.TryGetValue(key, out var value) ? value : key;

    public static readonly IReadOnlyDictionary<string, string> Defaults =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            // Thermal receipt
            ["Print_Item"] = "ITEM",
            ["Print_Qty"] = "QTY",
            ["Print_Rate"] = "RATE",
            ["Print_Amt"] = "AMT",
            ["Print_Total"] = "TOTAL",
            ["Print_BalanceDue"] = "BALANCE DUE",
            ["Print_Items"] = "Items",
            ["Print_BillNo"] = "Bill No",
            ["Print_Date"] = "Date",
            ["Print_Time"] = "Time",
            ["Print_Customer"] = "Customer",
            ["Print_ThankYou"] = "THANK YOU",
            ["Print_OfficeCopy"] = "OFFICE COPY",

            // Tenders
            ["Print_Cash"] = "Cash",
            ["Print_OnlineUpi"] = "Online/UPI",
            ["Print_Credit"] = "Credit",
            ["Print_Bank"] = "Bank",

            // Scan to pay
            ["Print_ScanToPay"] = "SCAN TO PAY WITH UPI",
            ["Print_Pay"] = "Pay",
            ["Print_UpiId"] = "UPI ID",
            ["Print_NotABill"] = "This is not a bill. Scanning does not confirm payment.",
            ["Finance_Amount"] = "AMOUNT",

            // Credit note
            ["Print_CreditNote"] = "CREDIT NOTE",
            ["Print_ReturnNo"] = "Return No",
            ["Print_AgainstBill"] = "Against Bill",
            ["Print_RefundedCash"] = "Refunded in cash",
            ["Print_RefundedOnline"] = "Refunded by UPI / bank",
            ["Print_TakenOffOutstanding"] = "Taken off outstanding",
            ["Print_Reason"] = "Reason",

            // A4 invoice
            ["Print_TaxInvoice"] = "TAX INVOICE",
            ["Print_Invoice"] = "INVOICE",
            ["Print_Phone"] = "Phone",
            ["Print_Gstin"] = "GSTIN",
            ["Print_State"] = "State",
            ["Print_Mobile"] = "Mobile",
            ["Print_Supply"] = "Supply",
            ["Print_SupplyIntraState"] = "Intra-State (CGST + SGST)",
            ["Print_SupplyInterState"] = "Inter-State (IGST)",
            ["Print_Hsn"] = "HSN",
            ["Print_Taxable"] = "Taxable",
            ["Print_GstRate"] = "GST%",
            ["Print_Tax"] = "Tax",
            ["Print_AmountInWords"] = "Amount in words",
            ["Print_Payments"] = "Payments",
            ["Print_TaxableValue"] = "Taxable Value",
            ["Print_SubTotal"] = "Sub Total",
            ["Print_Discount"] = "Discount",
            ["Print_Cgst"] = "CGST",
            ["Print_Sgst"] = "SGST",
            ["Print_Igst"] = "IGST",
            ["Print_Cess"] = "Cess",
            ["Print_RoundOff"] = "Round Off",
            ["Print_Paid"] = "Paid",
            ["Print_ForCompany"] = "For {0}",
            ["Print_AuthorisedSignatory"] = "Authorised Signatory",
            ["Print_Fssai"] = "FSSAI",
        };
}
