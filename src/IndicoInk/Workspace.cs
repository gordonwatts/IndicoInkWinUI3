using IndicoInk.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Data.Pdf;
using Windows.System;
using static IndicoInk.MainWindow;

namespace IndicoInk;

internal sealed partial class Workspace : IDisposable
{
    internal readonly MainWindow Host;
    internal readonly Book Book;
    internal readonly Talk Talk;
    internal readonly long Id;
    private readonly Material? material;
    private readonly string? path;
    private PdfDocument? pdf;
    private UglyToad.PdfPig.PdfDocument? links;
    private readonly List<SlidePage> pages = [];
    private readonly StackPanel roll = new()
    {
        Spacing = 12,
        HorizontalAlignment = HorizontalAlignment.Center,
    };
    private readonly ScrollViewer scroll = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollMode = ScrollMode.Enabled,
        ZoomMode = ZoomMode.Enabled,
        MinZoomFactor = 1,
        MaxZoomFactor = 4,
        IsTabStop = true,
    };
    private readonly NumberBox jump = new()
    {
        Minimum = 1,
        SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden,
        Width = 66,
    };
    private readonly TextBlock count = Label("");
    private readonly ComboBox tool = new()
    {
        ItemsSource = new[] { "Pen", "Text", "Eraser", "Pan" },
        SelectedIndex = 0,
    };
    private readonly HashSet<int> annotated;
    private readonly ComboBox marked = new()
    {
        PlaceholderText = "Annotated pages",
        MinWidth = 135,
    };
    private readonly DispatcherTimer update = new() { Interval = TimeSpan.FromMilliseconds(65) };
    private bool rendering,
        dirty,
        disposed,
        restored,
        positionUpdate;
    private bool saveAfterScroll;
    private int current = 1,
        reference = 1;
    private readonly ViewState saved;
    internal FrameworkElement Root { get; private set; } = null!;
    internal string Tool => tool.SelectedItem as string ?? "Pen";
    internal string Color => Host.Prefs.Colors[Host.Prefs.ColorIndex];
    internal float Thickness => Host.Prefs.Thickness;

    internal Workspace(MainWindow host, Book b, Talk talk, Material? m, string? path)
    {
        Host = host;
        Book = b;
        Talk = talk;
        material = m;
        this.path = path;
        Id = host.Db.Open(b);
        saved = host.Db.View(Id);
        annotated = host.Db.Pages(Id).ToHashSet();
    }

    public async Task Initialize()
    {
        if (path != null)
            pdf = await Slides.Open(path);
        int n = pdf == null ? Math.Max(1, saved.Pages) : (int)pdf.PageCount;
        for (int i = 1; i <= n; i++)
            Append(i);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(scroll, "SlideRoll");
        scroll.Content = roll;
        count.Text = "/ " + n;
        jump.Maximum = n;
        var colors = new ComboBox
        {
            ItemsSource = Host.Prefs.Colors,
            SelectedIndex = Host.Prefs.ColorIndex,
        };
        colors.SelectionChanged += (_, _) =>
        {
            if (colors.SelectedIndex >= 0)
            {
                Host.Prefs = Host.Prefs with { ColorIndex = colors.SelectedIndex };
                Host.SavePrefs();
            }
        };
        var width = new NumberBox
        {
            Minimum = .5,
            Maximum = 16,
            Value = Thickness,
            SmallChange = .5,
            Width = 95,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(width, "Pen thickness");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(colors, "Pen color");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tool, "Annotation tool");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(jump, "Page number");
        width.ValueChanged += (_, e) =>
        {
            if (double.IsFinite(e.NewValue))
            {
                Host.Prefs = Host.Prefs with { Thickness = (float)e.NewValue };
                Host.SavePrefs();
            }
        };
        Marked();
        marked.SelectionChanged += (_, _) =>
        {
            if (marked.SelectedItem is int page)
            {
                Go(page);
                marked.SelectedIndex = -1;
            }
        };
        jump.ValueChanged += (_, e) =>
        {
            if (!positionUpdate && double.IsFinite(e.NewValue))
                Go((int)e.NewValue);
        };
        var nav = Tools(
            Btn("‹ Agenda", Host.BackToAgenda),
            Label(Talk.Title, 18),
            Btn("Export talk", () => Host.ExportTalk(Talk)),
            Btn(Book.IsNotebook ? "Open slides" : "Notebook", () =>
            {
                if (!Book.IsNotebook)
                    Host.SwitchWorkspace(Talk, null);
                else if (Preferred() is Material m)
                    Host.SwitchWorkspace(Talk, m);
            }),
            Btn("Copy talk URL", () => Copy(Talk.Url))
        );
        var bar = Tools(
            Btn("Home", () => Go(1)),
            Btn("‹", () => Go(current - 1)),
            jump,
            count,
            Btn("›", () => Go(current + 1)),
            marked,
            tool,
            width,
            colors,
            Btn("Add text", () => Host.Run(_ => pages[current - 1].AddText())),
            Btn("Undo", () => History(false)),
            Btn("Redo", () => History(true)),
            Btn("−", () => Zoom(scroll.ZoomFactor / 1.25f)),
            Btn("+", () => Zoom(scroll.ZoomFactor * 1.25f)),
            Btn("Fit", () => Zoom(1))
        );
        var head = Column(nav, bar);
        FrameworkElement content = scroll;
        if (Book.IsNotebook)
        {
            head.Children.Add(Btn("Add note page", () =>
                {
                    Append(pages.Count + 1);
                    jump.Maximum = pages.Count;
                    count.Text = "/ " + pages.Count;
                    SizePages();
                    Go(pages.Count);
                    Save();
                }));
            content = await ReferencePane();
        }
        else if (material != null)
        {
            allPages.Visibility = Visibility.Collapsed;
            allPages.Click += (_, _) => ApplyBuilds();
            var linkButton = new Button { Content = "Page links" };
            linkButton.Click += (_, _) => PageLinks(linkButton, current);
            head.Children.Add(
                Tools(
                    Label(material.Title),
                    Btn("Copy slide URL", () => Copy(material.Url)),
                    linkButton,
                    allPages
                )
            );
        }
        Root = Sections(head, content);
        scroll.SizeChanged += (_, _) =>
        {
            SizePages();
            Queue();
        };
        scroll.ViewChanged += (_, e) =>
        {
            Queue();
            if (!e.IsIntermediate && restored)
                saveAfterScroll = true;
        };
        update.Tick += (_, _) =>
        {
            update.Stop();
            _ = Refresh();
        };
        Root.Loaded += (_, _) =>
        {
            SizePages();
            Root.UpdateLayout();
            scroll.ChangeView(saved.Left, saved.Offset, saved.Zoom, true);
            if (saved.Offset == 0 && saved.Page > 1)
                Go(saved.Page);
            restored = true;
            Queue();
            _ = DetectBuilds();
        };
        void Key(VirtualKey k, VirtualKeyModifiers mods, Action action)
        {
            var a = new KeyboardAccelerator { Key = k, Modifiers = mods };
            a.Invoked += (_, e) =>
            {
                action();
                e.Handled = true;
            };
            Root.KeyboardAccelerators.Add(a);
        }
        Key(VirtualKey.Z, VirtualKeyModifiers.Control, () => History(false));
        Key(VirtualKey.Y, VirtualKeyModifiers.Control, () => History(true));
        Key(VirtualKey.T, VirtualKeyModifiers.Control, () => tool.SelectedItem = "Text");
        Key(VirtualKey.P, VirtualKeyModifiers.Control, () => tool.SelectedItem = "Pen");
        Key(VirtualKey.E, VirtualKeyModifiers.Control, () => tool.SelectedItem = "Eraser");
        Key(VirtualKey.PageDown, 0, () => Go(current + 1));
        Key(VirtualKey.PageUp, 0, () => Go(current - 1));
    }

    private void Append(int number)
    {
        double ratio = 1.375;
        if (pdf != null)
        {
            using var page = pdf.GetPage((uint)number - 1);
            ratio = page.Size.Height / page.Size.Width;
        }
        var item = new SlidePage(this, number, ratio);
        pages.Add(item);
        roll.Children.Add(item.Frame);
    }

    private void SizePages()
    {
        var w = Math.Max(160, scroll.ActualWidth - 26);
        foreach (var p in pages)
            p.Size(w);
    }

    private void Queue()
    {
        if (disposed)
            return;
        dirty = true;
        if (!update.IsEnabled)
            update.Start();
    }

    private async Task Refresh()
    {
        if (rendering || disposed)
            return;
        rendering = true;
        try
        {
            do
            {
                dirty = false;
                var z = scroll.ZoomFactor;
                var top = scroll.VerticalOffset / z;
                var viewport = scroll.ViewportHeight / z;
                if (viewport <= 0)
                    return;
                var visible = new List<SlidePage>();
                double y = 0;
                int nearest = 1;
                foreach (var p in pages)
                {
                    if (p.Frame.Visibility == Visibility.Collapsed)
                        continue;
                    var end = y + p.Frame.Height;
                    if (y <= top + viewport * .22)
                        nearest = p.Number;
                    if (end >= top - viewport * .65 && y <= top + viewport * 1.65)
                        visible.Add(p);
                    else
                        p.Release();
                    y = end + roll.Spacing;
                }
                current = nearest;
                if (saveAfterScroll)
                {
                    Save();
                    saveAfterScroll = false;
                }
                positionUpdate = true;
                jump.Value = current;
                positionUpdate = false;
                foreach (var p in visible)
                {
                    if (disposed || dirty)
                        break;
                    await p.Load(
                        pdf,
                        (uint)
                            Math.Clamp(
                                p.Frame.Width * z * (Root.XamlRoot?.RasterizationScale ?? 1),
                                320,
                                2800
                            )
                    );
                }
            } while (dirty && !disposed);
        }
        catch (Exception e)
        {
            if (!disposed)
                Host.Report("Slide rendering failed. " + e.Message);
        }
        finally
        {
            rendering = false;
        }
    }

    private void Save()
    {
        if (restored && !disposed)
            Host.Db.SaveView(
                Id,
                new(
                    current,
                    scroll.ZoomFactor,
                    scroll.VerticalOffset,
                    scroll.HorizontalOffset,
                    pages.Count
                )
            );
    }

    internal void Pan(double dx, double dy) =>
        scroll.ChangeView(scroll.HorizontalOffset + dx, scroll.VerticalOffset + dy, null, true);

    private void Zoom(float z) => scroll.ChangeView(null, null, Math.Clamp(z, 1, 4));

    internal void Go(int page)
    {
        page = Math.Clamp(page, 1, pages.Count);
        if (pages[page - 1].Frame.Visibility == Visibility.Collapsed)
        {
            int step = page < current ? -1 : 1;
            while (
                page >= 1
                && page <= pages.Count
                && pages[page - 1].Frame.Visibility == Visibility.Collapsed
            )
                page += step;
            if (page < 1 || page > pages.Count)
                return;
        }
        var y = pages
            .Take(page - 1)
            .Where(p => p.Frame.Visibility == Visibility.Visible)
            .Sum(p => p.Frame.Height + roll.Spacing);
        Root.UpdateLayout();
        scroll.ChangeView(null, y * scroll.ZoomFactor, null, true);
        current = page;
        Queue();
    }

    private void History(bool redo)
    {
        if (Host.Db.History(Id, redo) is int page)
        {
            pages[page - 1].Reload();
            MarkChanged(page);
            Go(page);
        }
    }

    internal void MarkChanged(int page)
    {
        if (!Host.Db.HasMarks(Id, page))
            annotated.Remove(page);
        else
            annotated.Add(page);
        Marked();
        if (Book.IsNotebook && reference > 0 && Host.Db.Reference(Id, page) == null)
            Host.Db.Reference(Id, page, reference);
    }

    private void Marked() => marked.ItemsSource = annotated.Order().ToList();

    private Material? Preferred() => Host.DefaultDeck(Talk);

    private async Task<FrameworkElement> ReferencePane()
    {
        var m = Preferred();
        if (m == null)
        {
            reference = 0;
            return scroll;
        }
        var b = Book with { Deck = m.Url };
        var cached = Host.Db.CachePath(b);
        if (!File.Exists(cached))
        {
            reference = 0;
            return Sections(
                Btn("Open reference slides", () => Host.SwitchWorkspace(Talk, m)),
                scroll
            );
        }
        var doc = await Slides.Open(cached);
        reference = Math.Clamp(
            Host.Db.Reference(Id, saved.Page) ?? Host.Db.View(Host.Db.Open(b)).Page,
            1,
            (int)doc.PageCount
        );
        var image = new Image { Stretch = Stretch.Uniform };
        var button = new NumberBox
        {
            Minimum = 1,
            Maximum = doc.PageCount,
            Value = reference,
            Width = 105,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
        };
        async Task Display()
        {
            int page = reference;
            using var s = await Slides.Render(doc, page, 900);
            var img = new BitmapImage();
            await img.SetSourceAsync(s);
            if (page == reference && !disposed)
                image.Source = img;
        }
        await Display();
        button.ValueChanged += (_, e) =>
        {
            if (!double.IsFinite(e.NewValue))
                return;
            reference = (int)e.NewValue;
            Host.Db.Reference(Id, current, reference);
            Host.Run(_ => Display());
        };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(10) });
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        var left = Sections(Tools(Label("Reference slide"), button), image);
        var drag = new Thumb
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        drag.DragDelta += (_, e) =>
        {
            double w = Math.Clamp(
                grid.ColumnDefinitions[0].ActualWidth + e.HorizontalChange,
                100,
                Math.Max(100, grid.ActualWidth - 120)
            );
            grid.ColumnDefinitions[0].Width = new GridLength(w);
        };
        grid.Children.Add(left);
        Grid.SetColumn(drag, 1);
        grid.Children.Add(drag);
        Grid.SetColumn(scroll, 2);
        grid.Children.Add(scroll);
        return grid;
    }

    public void Dispose()
    {
        if (disposed)
            return;
        Save();
        disposed = true;
        update.Stop();
        foreach (var p in pages)
            p.Release();
        links?.Dispose();
        pdf = null;
    }
}
