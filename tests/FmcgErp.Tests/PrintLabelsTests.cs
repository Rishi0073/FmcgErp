using System.Globalization;
using System.Resources;
using FmcgErp.Desktop.Localization;
using FmcgErp.Domain;
using FmcgErp.Printing;

namespace FmcgErp.Tests;

/// <summary>
/// Guards the seam between the two places a printed label's English wording lives.
///
/// <see cref="PrintStrings"/> holds it for the printing library, which cannot see the desktop app's
/// resource files; <c>Strings.resx</c> holds it for the app, which overrides the library by passing
/// its own <c>loc</c>. Two homes for one string will drift the moment someone edits only one of
/// them, and the symptom — a receipt whose header says "AMT" and whose Hindi twin says something
/// else entirely — would not surface until a customer complained. So it is asserted here instead.
/// </summary>
public class PrintLabelsTests
{
    /// <summary>
    /// The desktop app's string table, read the same way <see cref="Tr"/> reads it.
    /// </summary>
    private static readonly ResourceManager Resources =
        new("FmcgErp.Desktop.Localization.Strings", typeof(Tr).Assembly);

    /// <summary>
    /// The keys one language file defines on its own — <c>tryParents: false</c>, so a key the file
    /// is missing does not quietly resolve to the English one behind it.
    /// </summary>
    private static IReadOnlySet<string> KeysIn(CultureInfo culture)
    {
        var set = Resources.GetResourceSet(culture, createIfNotExists: true, tryParents: false);
        Assert.NotNull(set);

        return set!.Cast<System.Collections.DictionaryEntry>()
            .Select(e => (string)e.Key)
            .ToHashSet(StringComparer.Ordinal);
    }

    private static Company Shop() => new()
    {
        Name = "Abirami Biscuit Stall",
        City = "Mumbai",
        Phone = "9820011223",
    };

    private static SalesInvoice Bill()
    {
        var invoice = new SalesInvoice
        {
            InvoiceNumber = "INV/2026-27/10254",
            InvoiceDateUtc = new DateTime(2026, 8, 10, 3, 5, 0, DateTimeKind.Utc),
            CustomerName = "ABC Stores",
            GrandTotal = 180m,
            PaidAmount = 100m,
            BalanceAmount = 80m,
        };

        invoice.Lines.Add(new SalesInvoiceLine
        {
            LineNumber = 1, ProductName = "Lays 50g",
            Quantity = 10m, UnitPrice = 18m, LineTotal = 180m,
        });

        invoice.Payments.Add(new SalesPayment { Mode = PaymentMode.Cash, Amount = 60m });
        invoice.Payments.Add(new SalesPayment { Mode = PaymentMode.Upi, Amount = 40m });
        return invoice;
    }

    private static SalesReturn CreditNote()
    {
        var salesReturn = new SalesReturn
        {
            ReturnNumber = "SR/2026-27/00007",
            InvoiceNumber = "INV/2026-27/10254",
            CustomerName = "ABC Stores",
            ReturnAmount = 36m,
            Settlement = ReturnSettlement.RefundCash,
            Reason = "Packet torn",
        };

        salesReturn.Lines.Add(new SalesReturnLine
        {
            ProductName = "Lays 50g", Quantity = 2m, UnitPrice = 18m, LineTotal = 36m,
        });

        return salesReturn;
    }

    [Fact]
    public void EveryPrintDefaultMatchesTheEnglishResource()
    {
        foreach (var (key, expected) in PrintStrings.Defaults)
        {
            // GetForLanguage returns the key itself when it is missing, so a key absent from the
            // resource file fails here with its own name in the message.
            Assert.Equal(expected, Tr.GetForLanguage(key, "en"));
        }
    }

    [Fact]
    public void EveryPrintResourceHasAnEnglishDefaultInThePrintingLibrary()
    {
        // The reverse direction: a label added to the app's string table but not to the library's
        // defaults prints as a raw key on any bill built without a translator — the draft preview
        // and every test in this suite included.
        foreach (var key in KeysIn(CultureInfo.InvariantCulture).Where(k => k.StartsWith("Print_")))
            Assert.True(PrintStrings.Defaults.ContainsKey(key), $"{key} has no English default");
    }

    [Fact]
    public void TheThreeLanguageFilesCarryTheSameKeys()
    {
        var english = KeysIn(CultureInfo.InvariantCulture);

        foreach (var code in new[] { "hi", "ta" })
        {
            // Proves the satellite really loaded before anything is concluded from it. Read with
            // fallback these files look complete even when empty, which would make the comparison
            // below pass while saying nothing.
            Assert.NotEqual(
                Tr.GetForLanguage("Print_TaxInvoice", "en"),
                Tr.GetForLanguage("Print_TaxInvoice", code));

            var translated = KeysIn(new CultureInfo(code));

            Assert.Empty(english.Except(translated, StringComparer.Ordinal));
            Assert.Empty(translated.Except(english, StringComparer.Ordinal));
        }
    }

    [Fact]
    public void ABillBuiltWithNoTranslatorPrintsWordsNotResourceKeys()
    {
        // The one failure this cannot be allowed to have: a receipt reading "Print_Total 180.00".
        foreach (var text in new[]
                 {
                     ThermalReceiptBuilder.Preview(Shop(), Bill(), ThermalPaper.Mm80),
                     ThermalReceiptBuilder.Preview(Shop(), Bill(), ThermalPaper.Mm58, "Office Copy"),
                     ThermalReceiptBuilder.PreviewCreditNote(
                         Shop(), CreditNote(), ThermalPaper.Mm80),
                     ThermalReceiptBuilder.PreviewUpiSlip(
                         Shop(), new UpiQrDetails("shop@upi", "Abirami", 180m), ThermalPaper.Mm80),
                 })
        {
            Assert.DoesNotContain("Print_", text);
            Assert.DoesNotContain("Finance_", text);
        }
    }

    [Fact]
    public void ALabelMissingFromTheDefaultsIsObviousRatherThanBlank()
    {
        // The fallback is the key, deliberately: an unmapped label should shout on the paper, not
        // leave a gap the cashier has to guess at.
        Assert.Equal("Print_NoSuchLabel", PrintStrings.Get("Print_NoSuchLabel"));
        Assert.Equal("TOTAL", PrintStrings.Get("Print_Total"));
    }
}
