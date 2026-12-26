using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SolidWorksMcp;

internal static class DrawingSupport
{
    internal static void Note(IModelDoc2 doc, string text, double x, double y, double height, bool bold = false)
    {
        doc.ClearSelection2(true);
        var note = doc.IInsertNote(text) ?? throw new InvalidOperationException($"Could not insert note {text}.");
        var annotation = note.IGetAnnotation();
        var format = annotation.IGetTextFormat(0);
        format.TypeFaceName = "Microsoft YaHei";
        format.CharHeight = height;
        format.Bold = bold;
        Check(annotation.ISetTextFormat(0, false, format) && annotation.SetPosition2(x, y, 0), $"Could not place note {text}.");
    }

    public static void PrintPdf(IModelDoc2 drawing, string path, bool scaleToFit = false)
    {
        const string printer = "Microsoft Print to PDF";
        drawing.ClearSelection2(true);
        drawing.Printer = printer;
        drawing.Extension.UsePageSetup = (int)swPageSetupInUse_e.swPageSetupInUse_Document;
        var setup = drawing.IPageSetup;
        double width = 0, height = 0;
        ((IDrawingDoc)drawing).IGetCurrentSheet().GetSize(ref width, ref height);
        setup.PrinterPaperSize = width > 0.4 ? 8 : 9; // Windows DMPAPER_A3 or DMPAPER_A4
        setup.Orientation = (int)(width > height ? swPageSetupOrientation_e.swPageSetupOrient_Landscape : swPageSetupOrientation_e.swPageSetupOrient_Portrait);
        setup.ScaleToFit = scaleToFit;
        var spec = (IPrintSpecification)drawing.Extension.GetPrintSpecification();
        spec.ResetPrintRange();
        spec.AddPrintRange(1, 1);
        if (scaleToFit) spec.ScaleMethod = (int)swPrintSelectionScaleFactor_e.swPrintCurrentSheet;
        spec.NumberOfCopies = 1;
        spec.PrintToFile = true;
        spec.PrintFile = path;
        spec.PrinterQueue = printer;
        drawing.Extension.PrintOut4(printer, path, spec);

        // PrintOut4 can return while the Windows spooler is still writing the file.
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        while (elapsed.Elapsed < TimeSpan.FromSeconds(30))
        {
            try
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (file.Length >= 8)
                {
                    var tail = new byte[Math.Min(file.Length, 1024)];
                    file.Seek(-tail.Length, SeekOrigin.End);
                    file.ReadExactly(tail);
                    if (tail.AsSpan().IndexOf("%%EOF"u8) >= 0)
                        return;
                }
            }
            catch (IOException) { /* Not yet created, or locked by the print driver. */ }
            Thread.Sleep(100);
        }
        throw new IOException($"The print driver did not finish writing {path}.");
    }

    private static void Check(bool success, string message)
    {
        if (!success)
            throw new InvalidOperationException(message);
    }
}
