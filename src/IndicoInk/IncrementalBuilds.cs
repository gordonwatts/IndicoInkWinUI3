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
    private bool buildsPending;
    private long lastInput;
    private readonly CancellationTokenSource comparison = new();

    internal void InkInput() => Interlocked.Exchange(ref lastInput, Environment.TickCount64);

    private bool FilteredBuild(int page) =>
        allPages.IsChecked != true && builds.Contains(page) && !annotated.Contains(page);

    internal void PointerEnded()
    {
        if (buildsPending) Queue();
    }

    private void ApplyBuilds(bool preservePosition = true)
    {
        if (pages.Any(p => p.HasPointer))
        {
            buildsPending = true;
            return;
        }
        buildsPending = false;
        // Include the space occupied by the navigator and spacing between pages.
        // Capturing the fraction before reflow preserves partial slides at any zoom.
        var fraction = preservePosition && restored && scroll.VerticalOffset > 0
            ? PageFraction() : (double?)null;
        // The empty roll has no usable scroll offset. Restore the last slide
        // explicitly when clearing a filter that hid every page.
        if (preservePosition && restored && !Empty && current > 1 &&
            emptySlides.Visibility == Visibility.Visible)
        {
            selectedSlide = current;
            // The scroll extent can still be zero until the next layout pass.
            presentationAnchor = (current, 0);
            fraction = 0;
        }
        var filter = Filter;
        if (filter.Select(current) is int selected && selected != current)
        {
            // Moving because a slide disappeared is not a new notebook link.
            SetCurrent(selected, saveLink: false);
            selectedSlide = selected;
            fraction = restored && preservePosition ? 0 : null;
        }
        foreach (var p in pages)
        {
            bool visible = filter.Includes(p.Number) && (p.Number == current || !FilteredBuild(p.Number));
            p.Frame.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (!visible) p.Release();
        }
        emptySlides.Visibility = Empty ? Visibility.Visible : Visibility.Collapsed;
        SyncNavigator(true);
        if (fraction.HasValue)
        {
            Root.UpdateLayout();
            var top = Empty ? 0 : PageTop(current) + fraction.Value * pages[current - 1].Frame.Height;
            scroll.ChangeView(null, Math.Max(0, top * scroll.ZoomFactor), null, true);
        }
        if (pageMenu.IsOpen) ListPages();
        updatePageLabel?.Invoke();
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
                // Use a separate document so speculative thumbnails don't
                // share the foreground renderer or its UI dispatcher.
                var token = comparison.Token;
                var folder = Host.Db.Folder;
                known = await Task.Run(async () =>
                {
                    var copy = await Slides.Open(path!);
                    var found = new List<int>();
                    Thumbnail? last = null;
                    for (int i = 1; i <= copy.PageCount; i++)
                    {
                        await Task.Delay(12, token);
                        while (Environment.TickCount64 - Interlocked.Read(ref lastInput) < 750)
                            await Task.Delay(125, token);
                        using var s = await Slides.Render(copy, i, 128);
                        using var input = s.AsStreamForRead();
                        using var img = new Bitmap(input);
                        var thumb = Thumbnail.From(img);
                        if (last != null && last.AddsContent(thumb))
                            found.Add(i - 1);
                        last = thumb;
                    }
                    token.ThrowIfCancellationRequested();
                    var result = found.ToArray();
                    using var db = new IndicoInk.Core.Library(folder, initialize: false);
                    db.Setting(key, result);
                    return result;
                }, token);
            }
            if (disposed)
                return;
            builds.UnionWith(known);
            allPages.Visibility = known.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            allPages.Content = $"Show {known.Length} incremental build(s)";
            // Refresh identifies the actual slide after the last scroll event.
            // Do not jump back to the previous page or to the top of a slide.
            if (builds.Count > 0)
            {
                buildsPending = true;
                Queue();
            }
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
