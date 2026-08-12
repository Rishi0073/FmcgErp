using FmcgErp.Domain;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace FmcgErp.Printing;

public interface IInvoicePdfService
{
    byte[] Render(Company company, SalesInvoice invoice, UpiQrDetails? upiQr = null);
    string SaveToFile(Company company, SalesInvoice invoice, string directory,
        UpiQrDetails? upiQr = null);

    /// <summary>Renders each page to a PNG, for an on-screen print preview.</summary>
    IReadOnlyList<byte[]> RenderPreviewImages(Company company, SalesInvoice invoice,
        UpiQrDetails? upiQr = null);
}

/// <summary>Renders the A4 tax invoice used for wholesale and GST-registered buyers.</summary>
public class InvoicePdfService : IInvoicePdfService
{
    static InvoicePdfService()
    {
        // QuestPDF is free under its Community licence for businesses below the revenue
        // threshold stated in its licence file — review that before commercial distribution.
        QuestPDF.Settings.License = LicenseType.Community;
    }

    public byte[] Render(Company company, SalesInvoice invoice, UpiQrDetails? upiQr = null) =>
        Build(company, invoice, upiQr).GeneratePdf();

    public string SaveToFile(Company company, SalesInvoice invoice, string directory,
        UpiQrDetails? upiQr = null)
    {
        Directory.CreateDirectory(directory);
        var safeNumber = invoice.InvoiceNumber.Replace('/', '-');
        var path = Path.Combine(directory, $"{safeNumber}.pdf");
        File.WriteAllBytes(path, Render(company, invoice, upiQr));
        return path;
    }

    public IReadOnlyList<byte[]> RenderPreviewImages(Company company, SalesInvoice invoice,
        UpiQrDetails? upiQr = null) =>
        Build(company, invoice, upiQr)
            .GenerateImages(new ImageGenerationSettings { RasterDpi = 120 })
            .ToList();

    private static IDocument Build(
        Company company, SalesInvoice invoice, UpiQrDetails? upiQr = null) =>
        Document.Create(doc =>
        {
            doc.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(1.2f, Unit.Centimetre);
                page.DefaultTextStyle(t => t.FontSize(9).FontFamily(Fonts.Calibri));

                page.Header().Element(c => Header(c, company, invoice));
                page.Content().Element(c => Content(c, invoice, company.IsGstEnabled, upiQr));
                page.Footer().Element(c => Footer(c, company, invoice));
            });
        });

    private static void Header(IContainer container, Company company, SalesInvoice invoice)
    {
        container.Column(col =>
        {
            // Calling an untaxed document a "tax invoice" would be wrong on its face, so an
            // unregistered business prints a plain invoice heading instead.
            col.Item().AlignCenter()
                .Text(company.IsGstEnabled ? "TAX INVOICE" : "INVOICE")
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
                        c.Item().Text($"Phone: {company.Phone}");
                    if (company.IsGstEnabled && !string.IsNullOrWhiteSpace(company.Gstin))
                        c.Item().Text($"GSTIN: {company.Gstin}").Bold();
                    c.Item().Text($"State: {company.StateName} ({company.StateCode})");
                });

                row.ConstantItem(210).Column(c =>
                {
                    c.Item().Text(t =>
                    {
                        t.Span("Invoice No: ").SemiBold();
                        t.Span(invoice.InvoiceNumber);
                    });
                    c.Item().Text(t =>
                    {
                        t.Span("Date: ").SemiBold();
                        t.Span($"{invoice.InvoiceDateUtc.ToLocalTime():dd-MM-yyyy HH:mm}");
                    });
                    c.Item().PaddingTop(6).Text("Billed To").SemiBold();
                    c.Item().Text(invoice.CustomerName);
                    if (!string.IsNullOrWhiteSpace(invoice.CustomerMobile))
                        c.Item().Text($"Mobile: {invoice.CustomerMobile}");
                    if (company.IsGstEnabled)
                    {
                        if (!string.IsNullOrWhiteSpace(invoice.CustomerGstin))
                            c.Item().Text($"GSTIN: {invoice.CustomerGstin}");
                        c.Item().Text(invoice.IsIntraState
                            ? "Supply: Intra-State (CGST + SGST)"
                            : "Supply: Inter-State (IGST)");
                    }
                });
            });

            col.Item().PaddingTop(6);
        });
    }

    private static void Content(IContainer container, SalesInvoice invoice, bool gstEnabled,
        UpiQrDetails? upiQr = null)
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
                    HeaderCell(h, "Description");
                    HeaderCell(h, "Qty", true);
                    HeaderCell(h, "Rate", true);

                    if (gstEnabled)
                    {
                        HeaderCell(h, "HSN");
                        HeaderCell(h, "Taxable", true);
                        HeaderCell(h, "GST%", true);
                        HeaderCell(h, "Tax", true);
                    }

                    HeaderCell(h, "Amount", true);
                });

                foreach (var line in invoice.Lines)
                {
                    BodyCell(table, line.LineNumber.ToString());
                    BodyCell(table, line.ProductName);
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
                    c.Item().Text("Amount in words").SemiBold();
                    c.Item().Text(NumberToWords.Rupees(invoice.GrandTotal)).Italic();

                    if (invoice.Payments.Count > 0)
                    {
                        c.Item().PaddingTop(8).Text("Payments").SemiBold();
                        foreach (var p in invoice.Payments)
                            c.Item().Text($"{p.Mode}: {p.Amount:0.00}");
                    }

                    // Scan-to-pay for whatever is still owed. Kept small: it is a convenience
                    // beside the figures, not the focus of the page.
                    if (upiQr is not null && upiQr.Amount > 0m)
                    {
                        c.Item().PaddingTop(10).Text("UPI Payment").SemiBold();
                        c.Item().PaddingTop(4).Width(96).Height(96)
                            .Image(UpiQr.Png(upiQr.Link, 8));
                        c.Item().PaddingTop(3).Text($"Scan to Pay {upiQr.Amount:0.00}");
                        c.Item().Text($"UPI ID: {upiQr.UpiId}").FontSize(9);
                    }
                });

                row.ConstantItem(230).Column(c =>
                {
                    Total(c, gstEnabled ? "Taxable Value" : "Sub Total", invoice.TaxableAmount);

                    if (invoice.LineDiscountTotal + invoice.BillDiscountAmount > 0m)
                        Total(c, "Discount", invoice.LineDiscountTotal + invoice.BillDiscountAmount);

                    if (gstEnabled)
                    {
                        if (invoice.IsIntraState)
                        {
                            Total(c, "CGST", invoice.CgstAmount);
                            Total(c, "SGST", invoice.SgstAmount);
                        }
                        else
                        {
                            Total(c, "IGST", invoice.IgstAmount);
                        }

                        if (invoice.CessAmount > 0m) Total(c, "Cess", invoice.CessAmount);
                    }

                    if (invoice.RoundOff != 0m) Total(c, "Round Off", invoice.RoundOff);

                    c.Item().PaddingTop(3).BorderTop(1).BorderColor(Colors.Grey.Medium);
                    Total(c, "Grand Total", invoice.GrandTotal, bold: true);

                    if (invoice.BalanceAmount != 0m)
                    {
                        Total(c, "Paid", invoice.PaidAmount);
                        Total(c, "Balance Due", invoice.BalanceAmount, bold: true);
                    }
                });
            });
        });
    }

    private static void Footer(IContainer container, Company company, SalesInvoice invoice)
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
                        c.Item().Text($"FSSAI: {company.FssaiNumber}").FontSize(7.5f);
                });

                row.ConstantItem(160).AlignRight().Column(c =>
                {
                    c.Item().PaddingTop(18).Text($"For {company.Name}").FontSize(8);
                    c.Item().PaddingTop(18).Text("Authorised Signatory").FontSize(8);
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
