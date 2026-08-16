using FmcgErp.Domain;
using QuestPDF.Drawing;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace FmcgErp.Printing;

public interface IInvoicePdfService
{
    byte[] Render(Company company, SalesInvoice invoice, UpiQrDetails? upiQr = null,
        Func<string, string>? loc = null, string? languageCode = null);

    string SaveToFile(Company company, SalesInvoice invoice, string directory,
        UpiQrDetails? upiQr = null, Func<string, string>? loc = null, string? languageCode = null);

    /// <summary>Renders each page to a PNG, for an on-screen print preview.</summary>
    IReadOnlyList<byte[]> RenderPreviewImages(Company company, SalesInvoice invoice,
        UpiQrDetails? upiQr = null, Func<string, string>? loc = null, string? languageCode = null);
}

/// <summary>Renders the A4 tax invoice used for wholesale and GST-registered buyers.</summary>
public class InvoicePdfService : IInvoicePdfService
{
    /// <summary>
    /// Windows' own Indic typeface, which covers Devanagari and Tamil in one file and is present on
    /// every machine this app runs on.
    /// </summary>
    private const string IndicFont = "Nirmala UI";

    static InvoicePdfService()
    {
        // QuestPDF is free under its Community licence for businesses below the revenue
        // threshold stated in its licence file — review that before commercial distribution.
        QuestPDF.Settings.License = LicenseType.Community;

        RegisterIndicFonts();
    }

    /// <summary>
    /// Makes Hindi and Tamil printable on the A4 invoice at all.
    ///
    /// QuestPDF draws only from fonts it has been handed and subsets them into the file, so without
    /// this an invoice in either script comes out as a row of empty boxes. Using the OS font rather
    /// than bundling Noto keeps the installer as small as
    /// <c>docs/adr/0002-built-in-offline-language-packs.md</c> asks it to be.
    /// </summary>
    private static void RegisterIndicFonts()
    {
        var folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Fonts");

        foreach (var file in new[] { "Nirmala.ttf", "NirmalaB.ttf" })
        {
            try
            {
                var path = Path.Combine(folder, file);
                if (!File.Exists(path)) continue;

                using var stream = File.OpenRead(path);
                FontManager.RegisterFont(stream);
            }
            catch
            {
                // A machine without the font prints English exactly as it always did. Missing
                // glyphs are a visible flaw; a bill that refuses to render is a stopped till.
            }
        }
    }

    public byte[] Render(Company company, SalesInvoice invoice, UpiQrDetails? upiQr = null,
        Func<string, string>? loc = null, string? languageCode = null) =>
        Build(company, invoice, upiQr, loc ?? PrintStrings.English, languageCode).GeneratePdf();

    public string SaveToFile(Company company, SalesInvoice invoice, string directory,
        UpiQrDetails? upiQr = null, Func<string, string>? loc = null, string? languageCode = null)
    {
        Directory.CreateDirectory(directory);
        var safeNumber = invoice.InvoiceNumber.Replace('/', '-');
        var path = Path.Combine(directory, $"{safeNumber}.pdf");
        File.WriteAllBytes(path, Render(company, invoice, upiQr, loc, languageCode));
        return path;
    }

    public IReadOnlyList<byte[]> RenderPreviewImages(Company company, SalesInvoice invoice,
        UpiQrDetails? upiQr = null, Func<string, string>? loc = null, string? languageCode = null) =>
        Build(company, invoice, upiQr, loc ?? PrintStrings.English, languageCode)
            .GenerateImages(new ImageGenerationSettings { RasterDpi = 120 })
            .ToList();

    private static IDocument Build(Company company, SalesInvoice invoice, UpiQrDetails? upiQr,
        Func<string, string> loc, string? languageCode) =>
        Document.Create(doc =>
        {
            doc.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(1.2f, Unit.Centimetre);

                // Calibri still sets the look of the page; Nirmala UI stands behind it purely to
                // supply the glyphs Calibri has never had. Latin text is untouched by this.
                page.DefaultTextStyle(t => t.FontSize(9).FontFamily(Fonts.Calibri, IndicFont));

                page.Header().Element(c => Header(c, company, invoice, loc));
                page.Content().Element(
                    c => Content(c, invoice, company.IsGstEnabled, loc, languageCode, upiQr));
                page.Footer().Element(c => Footer(c, company, invoice, loc));
            });
        });

    private static void Header(IContainer container, Company company, SalesInvoice invoice, Func<string, string> loc)
    {
        container.Column(col =>
        {
            // Calling an untaxed document a "tax invoice" would be wrong on its face, so an
            // unregistered business prints a plain invoice heading instead.
            col.Item().AlignCenter()
                .Text(company.IsGstEnabled ? loc("Print_TaxInvoice") : loc("Print_Invoice"))
                .FontSize(13).Bold().LetterSpacing(0.1f);
            col.Item().PaddingTop(4).BorderBottom(1).BorderColor(Colors.Grey.Medium);

            col.Item().PaddingTop(6).Row(row =>
            {
                row.RelativeItem().Column(c =>
                {
                    c.Item().Text(company.Name).FontSize(12).Bold();
                    foreach (var part in new[]
                             {
                                 company.Address1, company.Address2,
                                 string.Join(" ", new[] { company.City, company.Pincode }
                                     .Where(x => !string.IsNullOrWhiteSpace(x))),
                             }.Where(x => !string.IsNullOrWhiteSpace(x)))
                    {
                        c.Item().Text(part);
                    }

                    if (!string.IsNullOrWhiteSpace(company.Phone))
                        c.Item().Text($"{loc("Print_Phone")}: {company.Phone}");
                    if (company.IsGstEnabled && !string.IsNullOrWhiteSpace(company.Gstin))
                        c.Item().Text($"{loc("Print_Gstin")}: {company.Gstin}").Bold();
                    c.Item().Text($"{loc("Print_State")}: {company.StateName} ({company.StateCode})");
                });

                row.ConstantItem(210).Column(c =>
                {
                    c.Item().Text(t =>
                    {
                        t.Span($"{loc("Print_BillNo")}: ").SemiBold();
                        t.Span(invoice.InvoiceNumber);
                    });
                    c.Item().Text(t =>
                    {
                        t.Span($"{loc("Print_Date")}: ").SemiBold();
                        t.Span($"{invoice.InvoiceDateUtc.ToLocalTime():dd-MM-yyyy HH:mm}");
                    });
                    c.Item().PaddingTop(6).Text(loc("Print_Customer")).SemiBold();
                    c.Item().Text(invoice.CustomerName);
                    if (!string.IsNullOrWhiteSpace(invoice.CustomerMobile))
                        c.Item().Text($"{loc("Print_Mobile")}: {invoice.CustomerMobile}");
                    if (company.IsGstEnabled)
                    {
                        if (!string.IsNullOrWhiteSpace(invoice.CustomerGstin))
                            c.Item().Text($"{loc("Print_Gstin")}: {invoice.CustomerGstin}");
                        c.Item().Text($"{loc("Print_Supply")}: " + (invoice.IsIntraState
                            ? loc("Print_SupplyIntraState")
                            : loc("Print_SupplyInterState")));
                    }
                });
            });

            col.Item().PaddingTop(6);
        });
    }

    private static void Content(IContainer container, SalesInvoice invoice, bool gstEnabled,
        Func<string, string> loc, string? languageCode, UpiQrDetails? upiQr = null)
    {
        container.Column(col =>
        {
            col.Item().Table(table =>
            {
                table.ColumnsDefinition(c =>
                {
                    c.ConstantColumn(22);   // #
                    c.RelativeColumn(4);    // description
                    c.ConstantColumn(45);   // qty
                    c.ConstantColumn(50);   // rate

                    // The HSN, taxable, rate and tax columns only mean anything under GST;
                    // without it the bill is just item, quantity, rate, amount.
                    if (gstEnabled)
                    {
                        c.ConstantColumn(45);   // hsn
                        c.ConstantColumn(50);   // taxable
                        c.ConstantColumn(35);   // gst %
                        c.ConstantColumn(50);   // tax
                    }

                    c.ConstantColumn(58);   // total
                });

                table.Header(h =>
                {
                    HeaderCell(h, "#");
                    HeaderCell(h, loc("Print_Item"));
                    HeaderCell(h, loc("Print_Qty"), true);
                    HeaderCell(h, loc("Print_Rate"), true);

                    if (gstEnabled)
                    {
                        HeaderCell(h, loc("Print_Hsn"));
                        HeaderCell(h, loc("Print_Taxable"), true);
                        HeaderCell(h, loc("Print_GstRate"), true);
                        HeaderCell(h, loc("Print_Tax"), true);
                    }

                    HeaderCell(h, loc("Print_Amt"), true);
                });

                foreach (var line in invoice.Lines)
                {
                    BodyCell(table, line.LineNumber.ToString());
                    BodyCell(table, line.LocalizedName(languageCode));
                    BodyCell(table, $"{line.Quantity:0.###} {line.UomCode}", true);
                    BodyCell(table, $"{line.UnitPrice:0.00}", true);

                    if (gstEnabled)
                    {
                        var tax = line.CgstAmount + line.SgstAmount
                                                  + line.IgstAmount + line.CessAmount;

                        BodyCell(table, line.HsnCode ?? "");
                        BodyCell(table, $"{line.TaxableAmount:0.00}", true);
                        BodyCell(table, $"{line.GstRate:0.#}", true);
                        BodyCell(table, $"{tax:0.00}", true);
                    }

                    BodyCell(table, $"{line.LineTotal:0.00}", true);
                }
            });

            col.Item().PaddingTop(8).Row(row =>
            {
                row.RelativeItem().Column(c =>
                {
                    // Left in English deliberately: spelling out an amount in Indian numbering is
                    // its own piece of work, and the figure is printed in digits beside it anyway.
                    c.Item().Text(loc("Print_AmountInWords")).SemiBold();
                    c.Item().Text(NumberToWords.Rupees(invoice.GrandTotal)).Italic();

                    if (invoice.Payments.Count > 0)
                    {
                        c.Item().PaddingTop(8).Text(loc("Print_Payments")).SemiBold();
                        foreach (var p in invoice.Payments)
                            c.Item().Text($"{PrintLabels.Payment(p.Mode, loc)}: {p.Amount:0.00}");
                    }

                    // Scan-to-pay for whatever is still owed. Kept small: it is a convenience
                    // beside the figures, not the focus of the page.
                    if (upiQr is not null && upiQr.Amount > 0m)
                    {
                        c.Item().PaddingTop(10).Text(loc("Print_ScanToPay")).SemiBold();
                        c.Item().PaddingTop(4).Width(96).Height(96)
                            .Image(UpiQr.Png(upiQr.Link, 8));
                        c.Item().PaddingTop(3).Text($"{loc("Print_Pay")} {upiQr.Amount:0.00}");
                        c.Item().Text($"{loc("Print_UpiId")}: {upiQr.UpiId}").FontSize(9);
                    }
                });

                row.ConstantItem(230).Column(c =>
                {
                    Total(c, gstEnabled ? loc("Print_TaxableValue") : loc("Print_SubTotal"),
                        invoice.TaxableAmount);

                    if (invoice.LineDiscountTotal + invoice.BillDiscountAmount > 0m)
                        Total(c, loc("Print_Discount"),
                            invoice.LineDiscountTotal + invoice.BillDiscountAmount);

                    if (gstEnabled)
                    {
                        if (invoice.IsIntraState)
                        {
                            Total(c, loc("Print_Cgst"), invoice.CgstAmount);
                            Total(c, loc("Print_Sgst"), invoice.SgstAmount);
                        }
                        else
                        {
                            Total(c, loc("Print_Igst"), invoice.IgstAmount);
                        }

                        if (invoice.CessAmount > 0m) Total(c, loc("Print_Cess"), invoice.CessAmount);
                    }

                    if (invoice.RoundOff != 0m) Total(c, loc("Print_RoundOff"), invoice.RoundOff);

                    c.Item().PaddingTop(3).BorderTop(1).BorderColor(Colors.Grey.Medium);
                    Total(c, loc("Print_Total"), invoice.GrandTotal, bold: true);

                    if (invoice.BalanceAmount != 0m)
                    {
                        Total(c, loc("Print_Paid"), invoice.PaidAmount);
                        Total(c, loc("Print_BalanceDue"), invoice.BalanceAmount, bold: true);
                    }
                });
            });
        });
    }

    private static void Footer(IContainer container, Company company, SalesInvoice invoice, Func<string, string> loc)
    {
        container.Column(col =>
        {
            col.Item().PaddingTop(10).BorderTop(1).BorderColor(Colors.Grey.Lighten1);
            col.Item().PaddingTop(4).Row(row =>
            {
                row.RelativeItem().Column(c =>
                {
                    if (!string.IsNullOrWhiteSpace(company.InvoiceFooterNote))
                        c.Item().Text(company.InvoiceFooterNote).FontSize(7.5f);
                    if (!string.IsNullOrWhiteSpace(company.FssaiNumber))
                        c.Item().Text($"{loc("Print_Fssai")}: {company.FssaiNumber}").FontSize(7.5f);
                });

                row.ConstantItem(160).AlignRight().Column(c =>
                {
                    c.Item().PaddingTop(18).Text(PrintLabels.ForCompany(company.Name, loc))
                        .FontSize(8);
                    c.Item().PaddingTop(18).Text(loc("Print_AuthorisedSignatory")).FontSize(8);
                });
            });

            col.Item().AlignCenter().Text(t =>
            {
                t.CurrentPageNumber().FontSize(7);
                t.Span(" / ").FontSize(7);
                t.TotalPages().FontSize(7);
            });
        });
    }

    private static void HeaderCell(TableCellDescriptor h, string text, bool right = false)
    {
        var cell = h.Cell().Background(Colors.Grey.Lighten3).Padding(3).BorderBottom(1)
            .BorderColor(Colors.Grey.Medium);
        var t = right ? cell.AlignRight() : cell;
        t.Text(text).SemiBold().FontSize(8.5f);
    }

    private static void BodyCell(TableDescriptor table, string text, bool right = false)
    {
        var cell = table.Cell().PaddingVertical(2).PaddingHorizontal(3)
            .BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten2);
        var t = right ? cell.AlignRight() : cell;
        t.Text(text).FontSize(8.5f);
    }

    private static void Total(ColumnDescriptor col, string label, decimal value, bool bold = false)
    {
        col.Item().PaddingVertical(1).Row(row =>
        {
            var l = row.RelativeItem().Text(label).FontSize(9);
            var v = row.ConstantItem(90).AlignRight().Text($"{value:0.00}").FontSize(9);
            if (bold)
            {
                l.Bold();
                v.Bold();
            }
        });
    }
}




