using IndicoInk.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;
using static IndicoInk.MainWindow;

namespace IndicoInk;

internal sealed partial class Workspace
{
    internal sealed record SlideLink(string Url, string Label, Rect Area, int Page);
    private readonly Dictionary<int, List<SlideLink>> linkCache = [];

    internal List<SlideLink> LinksOn(int number)
    {
        if (linkCache.TryGetValue(number, out var known))
            return known;
        var result = new List<SlideLink>();
        if (path != null)
        {
            try
            {
                links ??= UglyToad.PdfPig.PdfDocument.Open(path);
                var page = links.GetPage(number);
                var display = page.CropBox.GetVisibleBounds(page.Rotation);
                foreach (var link in page.GetHyperlinks())
                {
                    if (Links.BrowserAddress(link.Uri) == null)
                        continue;
                    var bounds = link.Bounds;
                    var corners = new[] { bounds.TopLeft, bounds.TopRight, bounds.BottomLeft, bounds.BottomRight };
                    var left = Math.Clamp(corners.Min(p => p.X) / display.Width, 0, 1);
                    var right = Math.Clamp(corners.Max(p => p.X) / display.Width, 0, 1);
                    var top = Math.Clamp(1 - corners.Max(p => p.Y) / display.Height, 0, 1);
                    var bottom = Math.Clamp(1 - corners.Min(p => p.Y) / display.Height, 0, 1);
                    if (right > left && bottom > top)
                        result.Add(new(link.Uri, string.IsNullOrWhiteSpace(link.Text) ? link.Uri : link.Text,
                            new Rect(left, top, right - left, bottom - top), number));
                }
            }
            catch (Exception ex)
            {
                Host.Report("Could not read slide links. " + ex.Message);
            }
        }
        return linkCache[number] = result;
    }

    internal MenuFlyout LinkActions(SlideLink link)
    {
        var menu = new MenuFlyout();
        // PDF labels are arbitrary. Show the parsed host even when the link
        // is activated from the keyboard or a single-link slide skips the list.
        menu.Items.Add(new MenuFlyoutItem { Text = "Destination · " + Destination(link), IsEnabled = false });
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Command("Open in browser", () => Host.Run(_ => Launch(link.Url))));
        menu.Items.Add(Command("Copy link", () => Host.Copy(link.Url)));
        if (Links.Event(link.Url) != null && material != null)
            menu.Items.Add(Command("Open in IndicoInk", () => Host.FollowSlideLink(link.Url, Book, material, link.Page)));
        if (Links.Https(link.Url) is Uri uri && System.Text.RegularExpressions.Regex.IsMatch(uri.AbsolutePath,
            @"\.[A-Za-z0-9]{1,8}$"))
            menu.Items.Add(Command("Download", () => Host.Run(ct => DownloadLink(link.Url, ct))));
        return menu;
    }

    internal void RestoreLinkPage(int page)
    {
        // The link can be on a partially visible slide other than the saved current slide.
        if (Root.IsLoaded) Jump(page);
        else Root.Loaded += (_, _) => Jump(page);
    }

    private static string Destination(SlideLink link)
    {
        var uri = new Uri(link.Url);
        return uri.IsDefaultPort ? uri.IdnHost : $"{uri.IdnHost}:{uri.Port}";
    }

    internal void PageLinks(FrameworkElement anchor, int number)
    {
        var available = LinksOn(number);
        if (available.Count == 0)
        {
            Host.Report("No web links on this slide.");
            return;
        }
        if (available.Count == 1)
        {
            LinkActions(available[0]).ShowAt(anchor);
            return;
        }
        var menu = new MenuFlyout();
        foreach (var link in available)
        {
            var group = new MenuFlyoutSubItem { Text = $"{Destination(link)} · {link.Label}" };
            var actions = LinkActions(link);
            while (actions.Items.Count > 0)
            {
                var item = actions.Items[0];
                actions.Items.RemoveAt(0);
                group.Items.Add(item);
            }
            menu.Items.Add(group);
        }
        menu.ShowAt(anchor);
    }

    private async Task DownloadLink(string address, CancellationToken ct)
    {
        var uri = new Uri(address);
        var name = Uri.UnescapeDataString(uri.Segments.Last()).Replace("/", "");
        if (name.Length == 0)
            name = "download";
        var ext = Path.GetExtension(name);
        if (!System.Text.RegularExpressions.Regex.IsMatch(ext, @"^\.[A-Za-z0-9]{1,8}$"))
            ext = ".bin";
        var destination = await Host.SavePath(name, ext);
        if (destination == null)
            return;
        await Host.WithKey(async () =>
        {
            await DesktopSave.Download(destination, Host.Net, uri, Links.Event(Book.Event), ct);
            return true;
        });
        Host.Report("Saved " + destination);
    }
}
