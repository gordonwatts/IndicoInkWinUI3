using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Windows.Data.Pdf;

namespace IndicoInk;

internal static class BuildDetector
{
    internal static async Task<int[]> Detect(PdfDocument pdf, Func<Task> beforePage)
    {
        var found = new List<int>();
        Thumbnail? last = null;
        for (int i = 1; i <= pdf.PageCount; i++)
        {
            await beforePage();
            using var stream = await Slides.Render(pdf, i, 128);
            using var input = stream.AsStreamForRead();
            using var image = new Bitmap(input);
            var thumb = Thumbnail.From(image);
            if (last != null && last.AddsContent(thumb))
                found.Add(i - 1);
            last = thumb;
        }
        return found.ToArray();
    }

    private sealed record Thumbnail(int W, int H, byte[] Pixels, int[] Background)
    {
        public static Thumbnail From(Bitmap img)
        {
            var rect = new Rectangle(0, 0, img.Width, img.Height);
            var bitmap = img.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            var pixels = new byte[bitmap.Stride * img.Height];
            try
            {
                Marshal.Copy(bitmap.Scan0, pixels, 0, pixels.Length);
            }
            finally
            {
                img.UnlockBits(bitmap);
            }
            var edges = new Dictionary<int, int>();
            for (int y = 0; y < img.Height; y++)
            for (int x = 0; x < img.Width; x++)
            {
                if (x != 0 && x != img.Width - 1 && y != 0 && y != img.Height - 1)
                    continue;
                var i = (y * img.Width + x) * 4;
                var rgb = (pixels[i] >> 4) << 8 | (pixels[i + 1] >> 4) << 4 | pixels[i + 2] >> 4;
                edges[rgb] = edges.GetValueOrDefault(rgb) + 1;
            }
            var key = edges.MaxBy(p => p.Value).Key;
            return new(
                img.Width,
                img.Height,
                pixels,
                [(key >> 8) * 16 + 8, ((key >> 4) & 15) * 16 + 8, (key & 15) * 16 + 8]
            );
        }

        public bool AddsContent(Thumbnail next)
        {
            if (
                W != next.W
                || H != next.H
                || Background.Zip(next.Background, (a, b) => Math.Abs(a - b)).Sum() > 36
            )
                return false;
            int changed = 0,
                added = 0,
                foreground = 0,
                replaced = 0;
            for (int i = 0; i < Pixels.Length; i += 4)
            {
                int delta = 0,
                    before = 0,
                    after = 0;
                for (int k = 0; k < 3; k++)
                {
                    delta += Math.Abs(Pixels[i + k] - next.Pixels[i + k]);
                    before += Math.Abs(Pixels[i + k] - Background[k]);
                    after += Math.Abs(next.Pixels[i + k] - next.Background[k]);
                }
                // A dense new plot can dwarf all the text it replaces. Measure
                // losses against the original foreground, independently of gains.
                if (before > 36)
                {
                    foreground++;
                    if (delta > 36)
                        replaced++;
                }
                if (delta <= 36)
                    continue;
                changed++;
                if (after - before >= 24)
                    added++;
            }
            // Keep sparse or ambiguous pages. Allow a little variation, e.g.
            // a changing page number, only when the rest of the slide persists.
            return foreground >= 16 && replaced <= .03 * foreground
                && added >= 4 && changed <= .65 * W * H && added >= .85 * changed;
        }
    }
}
