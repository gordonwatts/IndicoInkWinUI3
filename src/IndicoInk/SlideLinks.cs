using IndicoInk.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;
using static IndicoInk.MainWindow;

namespace IndicoInk;

internal sealed partial class Workspace
{
    internal bool PageLinks(FrameworkElement anchor, int number, Point? point = null)
    {
        if (path == null)
            return false;
        try
        {
            links ??= UglyToad.PdfPig.PdfDocument.Open(path);
            var page = links.GetPage(number);
            var available = page.GetHyperlinks().Where(l => Links.Https(l.Uri) != null);
            if (point is Point hit)
            {
                var x = page.CropBox.Bounds.Left + hit.X / anchor.ActualWidth * page.Width;
                var y = page.CropBox.Bounds.Top - hit.Y / anchor.ActualHeight * page.Height;
                available = available.Where(l =>
                    x >= l.Bounds.Left
                    && x <= l.Bounds.Right
                    && y >= l.Bounds.Bottom
                    && y <= l.Bounds.Top
                );
            }
            var menu = new MenuFlyout();
            foreach (var link in available)
            {
                var url = link.Uri;
                var group = new MenuFlyoutSubItem
                {
                    Text = string.IsNullOrWhiteSpace(link.Text) ? url : link.Text,
                };
                void Action(string name, Action click)
                {
                    var item = new MenuFlyoutItem { Text = name };
                    item.Click += (_, _) => click();
                    group.Items.Add(item);
                }
                Action("Open in browser", () => Host.Run(_ => Launch(url)));
                Action("Copy link", () => Copy(url));
                if (Links.Event(url) != null)
                    Action("Open in IndicoInk", () => Host.OpenAddress(url));
                Action("Download", () => Host.Run(ct => DownloadLink(url, ct)));
                menu.Items.Add(group);
            }
            if (menu.Items.Count == 0)
            {
                if (point == null)
                    Host.Report("No web links on this slide.");
                return false;
            }
            if (point.HasValue)
                menu.ShowAt(anchor, point.Value);
            else
                menu.ShowAt(anchor);
            return true;
        }
        catch (Exception ex)
        {
            Host.Report("Could not read slide links. " + ex.Message);
            return false;
        }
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
        var tmp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = File.Create(tmp))
                await Host.Net.Read(uri, Links.Event(Book.Event), stream, 500_000_000, ct);
            File.Move(tmp, destination, true);
            Host.Report("Saved " + destination);
        }
        finally
        {
            File.Delete(tmp);
        }
    }
}
