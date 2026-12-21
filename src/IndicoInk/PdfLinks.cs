using IndicoInk.Core;
using UglyToad.PdfPig;

namespace IndicoInk;

internal sealed class PdfLinks : IDisposable
{
    private PdfDocument? doc;
    public bool PageFailed { get; private set; }

    public bool Open(string path)
    {
        try
        {
            doc = PdfDocument.Open(path);
            return true;
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            return false;
        }
    }

    public IReadOnlyList<(string Label, string Url)> Page(int number)
    {
        PageFailed = false;
        if (doc == null) return [];
        try
        {
            // Enumerate while inside the exception boundary. PdfPig may defer
            // parsing individual annotations until the sequence is consumed.
            return doc.GetPage(number).GetHyperlinks()
                .Where(l => Links.BrowserAddress(l.Uri) != null)
                .Select(l => (string.IsNullOrWhiteSpace(l.Text) ? l.Uri : l.Text, l.Uri))
                .ToList();
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            PageFailed = true;
            return [];
        }
    }

    public void Dispose() => doc?.Dispose();
}
