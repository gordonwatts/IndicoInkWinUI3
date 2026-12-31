using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace IndicoInk;

internal sealed partial class Workspace
{
    private readonly CheckBox allPages = new() { Visibility = Visibility.Collapsed };
    private readonly HashSet<int> builds = [];
    private bool buildsPending;
    private long lastInput;
    private readonly CancellationTokenSource comparison = new();

    internal void InkInput() => Interlocked.Exchange(ref lastInput, Environment.TickCount64);

    private BuildFilter BuildVisibility => new(allPages.IsChecked == true, builds, annotated);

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
            SetCurrent(selected);
            selectedSlide = selected;
            fraction = restored && preservePosition ? 0 : null;
        }
        int hidden = 0;
        var visibility = BuildVisibility;
        foreach (var p in pages)
        {
            bool hiddenBuild = visibility.Hidden(p.Number, current);
            if (hiddenBuild) hidden++;
            bool visible = filter.Includes(p.Number) && !hiddenBuild;
            p.Frame.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (!visible) p.Release();
        }
        // Annotated-only already excludes every unmarked build, independent of this preference.
        allPages.Visibility = builds.Count > 0 && !filter.Enabled ? Visibility.Visible : Visibility.Collapsed;
        allPages.Content = $"Show builds · {hidden} hidden";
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
            var key = IndicoInk.Core.Links.BuildCacheKey(stamp);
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
                    var result = await BuildDetector.Detect(copy, async () =>
                    {
                        await Task.Delay(12, token);
                        while (Environment.TickCount64 - Interlocked.Read(ref lastInput) < 750)
                            await Task.Delay(125, token);
                    });
                    token.ThrowIfCancellationRequested();
                    using var db = new IndicoInk.Core.Library(folder, initialize: false);
                    db.Setting(key, result);
                    return result;
                }, token);
            }
            if (disposed)
                return;
            builds.UnionWith(known);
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
}
