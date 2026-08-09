using System.Runtime.InteropServices;
using System.Text;

namespace FmcgErp.Printing;

/// <summary>
/// Sends bytes straight to a Windows print queue with no driver rendering in between.
/// Thermal printers expect raw ESC/POS; going through the normal GDI print path would rasterise
/// the receipt into a slow bitmap and lose the cut and drawer commands entirely.
/// </summary>
public static class RawPrinter
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DOCINFOW
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string pDocName;
        [MarshalAs(UnmanagedType.LPWStr)] public string? pOutputFile;
        [MarshalAs(UnmanagedType.LPWStr)] public string pDataType;
    }

    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool OpenPrinterW(string pPrinterName, out IntPtr hPrinter, IntPtr pd);

    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool ClosePrinter(IntPtr hPrinter);

    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool StartDocPrinterW(IntPtr hPrinter, int level, ref DOCINFOW di);

    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool EndDocPrinter(IntPtr hPrinter);

    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool StartPagePrinter(IntPtr hPrinter);

    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool EndPagePrinter(IntPtr hPrinter);

    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool WritePrinter(IntPtr hPrinter, IntPtr pBytes, int dwCount, out int dwWritten);

    /// <summary>Writes raw bytes to the named Windows printer. Throws on any spooler failure.</summary>
    public static void Send(string printerName, byte[] bytes)
    {
        if (string.IsNullOrWhiteSpace(printerName))
            throw new ArgumentException("No printer selected.", nameof(printerName));

        if (!OpenPrinterW(printerName, out var printer, IntPtr.Zero))
            throw new InvalidOperationException(
                $"Could not open printer '{printerName}'.", LastError());

        var unmanaged = IntPtr.Zero;
        var docStarted = false;
        var pageStarted = false;

        try
        {
            var di = new DOCINFOW
            {
                pDocName = "FMCG ERP Receipt",
                pDataType = "RAW",
            };

            if (!StartDocPrinterW(printer, 1, ref di))
                throw new InvalidOperationException("Printer rejected the document.", LastError());
            docStarted = true;

            if (!StartPagePrinter(printer))
                throw new InvalidOperationException("Printer rejected the page.", LastError());
            pageStarted = true;

            unmanaged = Marshal.AllocCoTaskMem(bytes.Length);
            Marshal.Copy(bytes, 0, unmanaged, bytes.Length);

            if (!WritePrinter(printer, unmanaged, bytes.Length, out var written)
                || written != bytes.Length)
            {
                throw new InvalidOperationException(
                    $"Only {written} of {bytes.Length} bytes reached the printer.", LastError());
            }
        }
        finally
        {
            if (unmanaged != IntPtr.Zero) Marshal.FreeCoTaskMem(unmanaged);
            if (pageStarted) EndPagePrinter(printer);
            if (docStarted) EndDocPrinter(printer);
            ClosePrinter(printer);
        }
    }

    public static void Send(string printerName, string escPosText) =>
        Send(printerName, Encoding.GetEncoding(437).GetBytes(escPosText));

    private static Exception LastError() => Marshal.GetExceptionForHR(
        Marshal.GetHRForLastWin32Error()) ?? new InvalidOperationException("Unknown spooler error.");

    /// <summary>Names of every print queue installed on this machine.</summary>
    public static IReadOnlyList<string> InstalledPrinters()
    {
        var list = new List<string>();
        foreach (string name in System.Drawing.Printing.PrinterSettings.InstalledPrinters)
            list.Add(name);
        return list;
    }
}
