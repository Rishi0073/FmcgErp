using FmcgErp.Core.Catalog;
using FmcgErp.Desktop.Localization;
using FmcgErp.Desktop.ViewModels;
using FmcgErp.Domain;
using FmcgErp.Printing;

namespace FmcgErp.Tests;

/// <summary>
/// The bill's language, from the item name that gets snapshotted onto the line through to the bytes
/// that reach the printer.
///
/// Two things are being pinned down. First, that a name only ever falls back — a product with no
/// Tamil name still prints, and a line the cashier renamed prints the rename rather than reverting
/// to the catalogue. Second, that Devanagari and Tamil leave as bitmaps while everything else stays
/// characters: CP437 turns those scripts into question marks, so a line the encoder cannot carry has
/// to be drawn, and a line it can must not be — rasters cost bytes and print more slowly.
/// </summary>
public class BillLanguageTests
{
    private const string TamilName = "லேஸ் 50கி";
    private const string HindiName = "लेज़ 50 ग्राम";

    /// <summary>
    /// Stands in for the WPF renderer. Records what it was asked to draw, which is the only way to
    /// tell "printed as an image" from "printed as characters" from outside the builder.
    /// </summary>
    private sealed class RecordingRaster : IReceiptTextRaster
    {
        public List<ReceiptTextRequest> Requests { get; } = new();

        public ReceiptRaster? Render(ReceiptTextRequest request)
        {
            Requests.Add(request);

            var height = request.DoubleSize ? 44 : 22;
            var dots = new bool[height, request.WidthDots];

            // A solid bar: the builder only reads the array, so what it depicts is immaterial.
            for (var y = 0; y < height; y++)
                for (var x = 0; x < request.WidthDots; x++)
                    dots[y, x] = true;

            return new ReceiptRaster(request.WidthDots, height, dots);
        }
    }

    private static Company Shop() => new()
    {
        Name = "Abirami Biscuit Stall",
        City = "Mumbai",
        Phone = "9820011223",
    };

    private static SalesInvoice Bill(string? languageCode = null, bool translated = true)
    {
        var invoice = new SalesInvoice
        {
            InvoiceNumber = "INV/2026-27/10254",
            InvoiceDateUtc = new DateTime(2026, 8, 10, 3, 5, 0, DateTimeKind.Utc),
            CustomerName = "ABC Stores",
            PrintLanguageCode = languageCode,
            GrandTotal = 180m,
            PaidAmount = 180m,
        };

        invoice.Lines.Add(new SalesInvoiceLine
        {
            LineNumber = 1, ProductName = "Lays 50g",
            ProductNameTamil = translated ? TamilName : null,
            ProductNameHindi = translated ? HindiName : null,
            Quantity = 10m, UnitPrice = 18m, LineTotal = 180m,
        });

        invoice.Payments.Add(new SalesPayment { Mode = PaymentMode.Cash, Amount = 180m });
        return invoice;
    }

    /// <summary>Where a <c>GS v 0</c> raster block starts, or -1 if the stream has none.</summary>
    private static int IndexOfRaster(byte[] bytes)
    {
        for (var i = 0; i < bytes.Length - 2; i++)
            if (bytes[i] == 0x1D && bytes[i + 1] == (byte)'v' && bytes[i + 2] == (byte)'0')
                return i;

        return -1;
    }

    // ── the name a line prints ────────────────────────────────────────────────────────────────

    [Fact]
    public void ALinePrintsTheNameForTheLanguageTheBillWasRungUpIn()
    {
        var line = Bill().Lines[0];

        Assert.Equal(TamilName, line.LocalizedName("ta"));
        Assert.Equal(HindiName, line.LocalizedName("hi"));
        Assert.Equal("Lays 50g", line.LocalizedName("en"));
    }

    [Fact]
    public void AnUntranslatedProductStillPrintsItsEnglishName()
    {
        // The common case in a real catalogue: a few thousand products, a few hundred translated.
        var line = Bill(translated: false).Lines[0];

        Assert.Equal("Lays 50g", line.LocalizedName("ta"));
        Assert.Equal("Lays 50g", line.LocalizedName("hi"));
    }

    [Fact]
    public void ABillSavedBeforeBillLanguagesExistedPrintsInEnglish()
    {
        // PrintLanguageCode is null on every bill already in the database.
        var line = Bill().Lines[0];

        Assert.Equal("Lays 50g", line.LocalizedName(null));
    }

    [Fact]
    public void ABlankTranslationIsTreatedAsNoTranslation()
    {
        // Whitespace reaches these columns from a cleared grid cell or a trimmed import.
        var line = new SalesInvoiceLine
        {
            ProductName = "Lays 50g", ProductNameTamil = "   ", ProductNameHindi = "",
        };

        Assert.Equal("Lays 50g", line.LocalizedName("ta"));
        Assert.Equal("Lays 50g", line.LocalizedName("hi"));
    }

    [Fact]
    public void AnUnnamedQuickSaleLinePrintsAsItemInEveryLanguage()
    {
        var line = new SalesInvoiceLine { ProductName = "", IsQuickSale = true };

        Assert.Equal("Item", line.LocalizedName("ta"));
        Assert.Equal("Item", line.LocalizedName("en"));
    }

    [Fact]
    public void ARenamedLinePrintsTheRenameInEveryLanguage()
    {
        // The cashier typed over the name at the counter — "Lays 50g (torn packet)" or similar. The
        // catalogue's Tamil name no longer describes what is being charged for, so keeping it would
        // print one thing in English and a different thing in Tamil for the same line.
        var line = new BillLineViewModel(
            new ProductLookup
            {
                Id = 7, Name = "Lays 50g", NameTamil = TamilName, NameHindi = HindiName,
            },
            quantity: 1m, unitPrice: 18m);

        line.Name = "Lays 50g damaged";

        Assert.Equal("Lays 50g damaged", line.NameEnglish);
        Assert.Null(line.NameTamil);
        Assert.Null(line.NameHindi);
    }

    [Fact]
    public void ACreditNoteLineFallsBackTheSameWayTheBillDid()
    {
        var line = new SalesReturnLine
        {
            ProductName = "Lays 50g", ProductNameTamil = TamilName,
            Quantity = 2m, UnitPrice = 18m, LineTotal = 36m,
        };

        Assert.Equal(TamilName, line.LocalizedName("ta"));
        Assert.Equal("Lays 50g", line.LocalizedName("hi"));
        Assert.Equal("Lays 50g", line.LocalizedName(null));

        line.ProductName = "";
        Assert.Equal("Item", line.LocalizedName("hi"));
    }

    // ── what leaves as characters and what leaves as a bitmap ─────────────────────────────────

    [Theory]
    [InlineData(ThermalPaper.Mm58)]
    [InlineData(ThermalPaper.Mm80)]
    public void AnEnglishBillIsUnchangedByHavingARendererAvailable(ThermalPaper paper)
    {
        var recorder = new RecordingRaster();

        var plain = ThermalReceiptBuilder.Build(
            Shop(), Bill("en"), paper, openCashDrawer: false, languageCode: "en");
        var withRenderer = ThermalReceiptBuilder.Build(
            Shop(), Bill("en"), paper, openCashDrawer: false, languageCode: "en",
            textRaster: recorder);

        // Nothing on an English bill needs drawing, so the two streams must be identical byte for
        // byte — the renderer is dormant, not merely tidy.
        Assert.Equal(plain, withRenderer);
        Assert.Empty(recorder.Requests);
        Assert.Equal(-1, IndexOfRaster(withRenderer));
    }

    [Fact]
    public void ATamilItemNameIsDrawnRatherThanSentAsQuestionMarks()
    {
        var recorder = new RecordingRaster();

        var bytes = ThermalReceiptBuilder.Build(
            Shop(), Bill("ta"), ThermalPaper.Mm80, openCashDrawer: false, languageCode: "ta",
            textRaster: recorder);

        Assert.Contains(recorder.Requests, r => r.Text.Contains(TamilName));
        Assert.True(IndexOfRaster(bytes) > 0, "no GS v 0 block was written");
    }

    [Fact]
    public void OnlyTheIndicLinesAreDrawn()
    {
        var recorder = new RecordingRaster();

        ThermalReceiptBuilder.Build(
            Shop(), Bill("hi"), ThermalPaper.Mm80, openCashDrawer: false, languageCode: "hi",
            textRaster: recorder);

        // The figures under the name, the bill number and the shop's phone are all plain ASCII and
        // must keep their fast, crisp, exactly-aligned monospace path.
        foreach (var request in recorder.Requests)
        {
            var whole = request.Text + request.RightText;

            Assert.DoesNotContain("18.00", whole);
            Assert.DoesNotContain("10254", whole);
            Assert.DoesNotContain("9820011223", whole);
        }
    }

    [Fact]
    public void AmountsStayFlushRightOfTheLabelTheyBelongTo()
    {
        var recorder = new RecordingRaster();

        ThermalReceiptBuilder.Build(
            Shop(), Bill("ta"), ThermalPaper.Mm80, openCashDrawer: false, languageCode: "ta",
            loc: key => Tr.GetForLanguage(key, "ta"),
            textRaster: recorder);

        // Space padding aligns nothing in a proportional bitmap, so a label and its amount have to
        // be handed over as one request with the value marked as the right-hand part.
        var total = Assert.Single(recorder.Requests, r => r.RightText == "180.00" && r.DoubleSize);

        Assert.False(string.IsNullOrWhiteSpace(total.Text));
        Assert.Equal(576, total.WidthDots);
    }

    [Fact]
    public void EveryRequestIsToldTheRollItHasToFitOn()
    {
        foreach (var (paper, dots) in new[]
                 {
                     (ThermalPaper.Mm58, 384), (ThermalPaper.Mm80, 576),
                 })
        {
            var recorder = new RecordingRaster();

            ThermalReceiptBuilder.Build(
                Shop(), Bill("ta"), paper, openCashDrawer: false, languageCode: "ta",
                textRaster: recorder);

            Assert.NotEmpty(recorder.Requests);
            Assert.All(recorder.Requests, r => Assert.Equal(dots, r.WidthDots));
        }
    }

    [Fact]
    public void WithNoRendererTamilDegradesToCharactersInsteadOfFailing()
    {
        // A shop whose printer driver route cannot rasterize still gets a bill: the code page
        // substitutes '?' for each Tamil glyph. Illegible item names beat a stopped till.
        var bytes = ThermalReceiptBuilder.Build(
            Shop(), Bill("ta"), ThermalPaper.Mm80, openCashDrawer: false, languageCode: "ta");

        Assert.Equal(-1, IndexOfRaster(bytes));
        Assert.Contains((byte)'?', bytes);
        Assert.Equal(new byte[] { 0x1D, (byte)'V', 66, 0 }, bytes[^4..]);
    }

    [Fact]
    public void TheOnScreenPreviewShowsTheRealScriptWithoutNeedingARenderer()
    {
        // The preview never reaches the encoder, so it can print the scripts as text. This is what
        // the payment dialog shows the cashier before the bill is saved.
        var text = ThermalReceiptBuilder.Preview(
            Shop(), Bill("ta"), ThermalPaper.Mm80, languageCode: "ta");

        Assert.Contains(TamilName, text);
        Assert.DoesNotContain("?", text);
    }

    [Theory]
    [InlineData(ThermalPaper.Mm58, 32)]
    [InlineData(ThermalPaper.Mm80, 48)]
    public void AHindiPreviewStillFitsTheRoll(ThermalPaper paper, int width)
    {
        var text = ThermalReceiptBuilder.Preview(
            Shop(), Bill("hi"), paper, languageCode: "hi",
            loc: key => Tr.GetForLanguage(key, "hi"));

        foreach (var line in text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
            Assert.True(line.Length <= width, $"'{line}' is {line.Length} chars, max {width}");
    }

    // ── resolving which language to print in ──────────────────────────────────────────────────

    [Fact]
    public void AnExplicitLanguageIsHonouredAsGiven()
    {
        Assert.Equal("ta", Tr.ResolveCode("ta"));
        Assert.Equal("hi", Tr.ResolveCode("hi"));
        Assert.Equal("en", Tr.ResolveCode("en"));
    }

    [Fact]
    public void FollowTheScreenAndNoPreferenceMeanTheSameThing()
    {
        // "pos" is the saved setting for "print in whatever language the counter is in"; null is an
        // old bill that carries no language. Both defer to the screen, and to a definite code.
        var followScreen = Tr.ResolveCode("pos");

        Assert.Equal(followScreen, Tr.ResolveCode(null));
        Assert.Contains(followScreen, new[] { "en", "hi", "ta" });
    }
}
