using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Data.Pdf;

namespace IndicoInk;

internal sealed partial class Workspace
{
    private readonly CheckBox allPages = new()
    {
        Content = "Show incremental builds",
        IsChecked = false,
    };
    private readonly HashSet<int> builds = [];

    private void ApplyBuilds()
    {
        foreach (var p in pages)
            p.Frame.Visibility =
                builds.Contains(p.Number) && allPages.IsChecked != true
                && !annotated.Contains(p.Number)
                    ? Visibility.Collapsed
                    : Visibility.Visible;
        if (pageMenu.IsOpen) ListPages();
        Queue();
    }

    private async Task DetectBuilds()
    {
        var document = pdf;
        if (document == null || document.PageCount < 2)
            return;
        try
        {
            var stamp = new FileInfo(path!);
            var key =
                "builds/"
                + IndicoInk.Core.Links.Hash(
                    path! + stamp.Length + "|" + stamp.LastWriteTimeUtc.Ticks
                );
            var known = Host.Db.Setting<int[]>(key);
            if (known == null)
            {
                var found = new List<int>();
                Thumbnail? last = null;
                for (int i = 1; i <= document.PageCount; i++)
                {
                    if (disposed)
                        return;
                    using var s = await Slides.Render(document, i, 128);
                    using var input = s.AsStreamForRead();
                    using var img = new Bitmap(input);
                    var thumb = Thumbnail.From(img);
                    if (last != null && last.AddsContent(thumb))
                        found.Add(i - 1);
                    last = thumb;
                    await Task.Delay(12);
                }
                known = found.ToArray();
                if (!disposed)
                    Host.Db.Setting(key, known);
            }
            if (disposed)
                return;
            builds.UnionWith(known);
            allPages.Visibility = known.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            allPages.Content = $"Show {known.Length} incremental build(s)";
            // Keep the page the attendee was reading on screen when filtering completes.
            var visible = current;
            ApplyBuilds();
            if (builds.Count > 0)
                Go(visible);
        }
        catch (Exception ex)
        {
            if (!disposed)
                Host.Report("Could not compare incremental slides. " + ex.Message);
        }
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
                added = 0;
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
                if (delta <= 36)
                    continue;
                changed++;
                if (after - before >= 24)
                    added++;
            }
            return added >= 4 && changed <= .65 * W * H && added >= .85 * changed;
        }
    }
}
