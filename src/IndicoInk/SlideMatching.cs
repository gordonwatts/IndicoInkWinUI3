using System.Security.Cryptography;
using Windows.Data.Pdf;

namespace IndicoInk;

internal static class SlideMatching
{
    // Compare both whole documents, including unannotated pages. A repeated
    // slide in either deck cannot identify which occurrence the user meant.
    internal static async Task<Dictionary<int, int>> Compare(string before, string after, CancellationToken ct)
    {
        var original = await Index(await Slides.Open(before), ct);
        var replacement = await Index(await Slides.Open(after), ct);
        return original.Where(p => p.Value > 0 && replacement.GetValueOrDefault(p.Key) > 0)
            .ToDictionary(p => p.Value, p => replacement[p.Key]);
    }

    private static async Task<Dictionary<(double, double, string), int>> Index(
        PdfDocument pdf, CancellationToken ct)
    {
        var index = new Dictionary<(double, double, string), int>();
        for (int number = 1; number <= pdf.PageCount; number++)
        {
            ct.ThrowIfCancellationRequested();
            using var page = pdf.GetPage((uint)number - 1);
            var size = page.Size;
            // Use a lossless render, with the longest edge at 2048 pixels.
            // Refuse extremely narrow pages instead of trusting a tiny image.
            var width = (uint)(2048 * Math.Min(1, size.Width / size.Height));
            if (width < 512 || size.Width > 4 * size.Height) continue;
            using var png = await Slides.Render(pdf, number, width);
            using var stream = png.AsStreamForRead();
            var key = (size.Width, size.Height, Convert.ToHexString(await SHA256.HashDataAsync(stream, ct)));
            if (!index.TryAdd(key, number)) index[key] = 0;
        }
        return index;
    }
}
