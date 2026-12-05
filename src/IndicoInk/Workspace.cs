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
    private readonly int? referenceStart;
    private Workspace? referenceEditor;
    private Action<int>? pageChanged;
    private Action? syncPen;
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
    private readonly CheckBox onlyMarked = new() { Content = "List only annotated pages" };
    private readonly TextBlock zoomLabel = Label("100%", 12);
    private Button undo = null!, redo = null!;
    private Action<int>? followReference;
    private readonly TextBlock count = Label("");
    private readonly Dictionary<string, ToggleButton> toolButtons = [];
    private Flyout? toolFlyout;
    internal SlidePage? TextPage { get; set; }
    private readonly HashSet<int> annotated;
    private readonly ListView pageList = new()
    {
        IsItemClickEnabled = true, SelectionMode = ListViewSelectionMode.None, MaxHeight = 220, MinWidth = 180,
    };
    private readonly Flyout pageMenu = new();
    private sealed record PageChoice(int Number, bool Annotated)
    {
        public override string ToString() => Annotated ? $"{Number}  ·  Annotated" : Number.ToString();
    }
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
    internal string Tool { get; private set; } = "Pen";
    internal string Color => Host.Prefs.Colors[Host.Prefs.ColorIndex];
    internal float Thickness => Host.Prefs.Thickness;

    internal Workspace(MainWindow host, Book b, Talk talk, Material? m, string? path, int? referenceStart = null)
    {
        Host = host;
        Book = b;
        Talk = talk;
        material = m;
        this.path = path;
        this.referenceStart = referenceStart;
        Id = host.Db.Open(b);
        saved = host.Db.View(Id);
        annotated = host.Db.Pages(Id).ToHashSet();
    }

    public async Task Initialize()
    {
        if (path != null)
            pdf = await Slides.Open(path);
        int n = pdf == null ? Math.Max(saved.Pages, annotated.DefaultIfEmpty(0).Max() + 1) : (int)pdf.PageCount;
        for (int i = 1; i <= n; i++)
            Append(i);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(scroll, "SlideRoll");
        scroll.Content = roll;
        scroll.Background = (Brush)Application.Current.Resources["SystemControlBackgroundChromeMediumLowBrush"];
        count.Text = "/ " + n;
        jump.Maximum = n;
        var colors = new DropDownButton { Content = Swatch(Color) };
        var palette = new MenuFlyout();
        colors.Flyout = palette;
        for (var i = 0; i < Host.Prefs.Colors.Length; i++)
        {
            var slot = i;
            var hex = Host.Prefs.Colors[i];
            var choice = new ToggleMenuFlyoutItem
            {
                Text = ColorName(hex),
                Icon = new FontIcon { Glyph = "■", Foreground = new SolidColorBrush(InkColor(hex)) },
                IsChecked = i == Host.Prefs.ColorIndex,
            };
            choice.Click += (_, _) =>
            {
                Host.Prefs = Host.Prefs with { ColorIndex = slot };
                Host.SavePrefs();
            };
            palette.Items.Add(choice);
        }
        ToolTipService.SetToolTip(colors, "Pen color · " + ColorName(Color));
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
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(jump, "Page number");
        width.ValueChanged += (_, e) =>
        {
            if (double.IsFinite(e.NewValue) && (float)e.NewValue != Thickness)
            {
                Host.Prefs = Host.Prefs with { Thickness = (float)e.NewValue };
                Host.SavePrefs();
            }
        };
        syncPen = () =>
        {
            colors.Content = Swatch(Color);
            ToolTipService.SetToolTip(colors, "Pen color · " + ColorName(Color));
            width.Value = Thickness;
            for (int i = 0; i < palette.Items.Count; i++)
                ((ToggleMenuFlyoutItem)palette.Items[i]).IsChecked = i == Host.Prefs.ColorIndex;
        };
        Host.PreferencesChanged += syncPen;
        Marked();
        pageList.ItemClick += (_, e) =>
        {
            var choice = (PageChoice)e.ClickedItem;
            pageMenu.Hide();
            Go(choice.Number);
        };
        pageMenu.Opening += (_, _) => ListPages();
        jump.ValueChanged += (_, e) =>
        {
            if (!positionUpdate && double.IsFinite(e.NewValue))
                Go((int)e.NewValue);
        };
        var heading = Label(Talk.Title, 18);
        heading.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        heading.TextTrimming = TextTrimming.CharacterEllipsis;
        heading.MaxLines = 2;
        ToolTipService.SetToolTip(heading, Talk.Title);
        var actions = Tools();
        if (!Book.IsNotebook || Preferred() != null)
            actions.Children.Add(Btn(Book.IsNotebook ? "Open slides" : "Notebook",
                () => Host.SwitchWorkspace(Talk, Book.IsNotebook ? Preferred() : null)));
        actions.Children.Add(IconButton(Symbol.Save, "Export talk", () => Host.ExportTalk(Talk)));
        var extra = new List<MenuFlyoutItemBase> { Command("Copy talk URL", () => Host.Copy(Talk.Url)) };
        if (material != null)
            extra.Add(Command("Copy slide URL", () => Host.Copy(material.Url)));
        extra.Add(Command("Full screen (F11)", Host.ToggleFullscreen));
        actions.Children.Add(More("Talk actions", extra.ToArray()));
        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        header.Children.Add(IconButton(Symbol.Back, "Back to agenda", Host.BackToAgenda));
        Grid.SetColumn(heading, 1);
        if (material != null && Talk.Materials.Count(m => m.IsSlide) > 1)
        {
            var identity = Column(heading, Caption(material.Title));
            identity.Spacing = 0;
            Grid.SetColumn(identity, 1);
            header.Children.Add(identity);
        }
        else
            header.Children.Add(heading);
        Grid.SetColumn(actions, 2);
        header.Children.Add(actions);

        var navigate = new Button { Content = "Pages" };
        var navigation = Column(Tools(IconButton(Symbol.Home, "First page", () => Go(1)),
            jump, count));
        if (!Book.IsNotebook)
        {

            allPages.Visibility = Visibility.Collapsed;
            allPages.Click += (_, _) => ApplyBuilds();
            navigation.Children.Add(allPages);
        }
        onlyMarked.Click += (_, _) => ListPages();
        navigation.Children.Add(onlyMarked);
        navigation.Children.Add(Named(pageList, "Page navigator"));
        pageMenu.Content = navigation;
        navigate.Flyout = pageMenu;
        undo = IconButton(Symbol.Undo, "Undo", () => History(false));
        redo = IconButton(Symbol.Redo, "Redo", () => History(true));
        ToolTipService.SetToolTip(undo, "Undo (Ctrl+Z)");
        ToolTipService.SetToolTip(redo, "Redo (Ctrl+Y)");
        UpdateHistory();
        var tools = Row();
        foreach (string name in new[] { "Pen", "Text", "Eraser", "Pan" })
        {
            var button = Named(new ToggleButton { Content = name, IsChecked = name == Tool },
                referenceStart.HasValue ? "Reference " + name : name);
            ToolTipService.SetToolTip(button, name == "Text" ? "Text (Ctrl+T) · Click the page to type" : name);
            button.Click += (_, _) => SelectTool(name);
            toolButtons.Add(name, button);
            tools.Children.Add(button);
        }
        tools.Spacing = 2;
        var pens = Row(Named(colors, "Pen color"), Named(width, "Pen thickness"));
        var edits = Row(undo, redo);
        var paging = Row(IconButton(Symbol.Back, referenceStart == null ? "Previous page" : "Previous reference slide", () => Step(-1)), navigate,
            IconButton(Symbol.Forward, referenceStart == null ? "Next page" : "Next reference slide", () => Step(1)));
        var zoom = Row(IconButton(Symbol.ZoomOut, "Zoom out", () => Zoom(scroll.ZoomFactor / 1.25f)),
            Named(zoomLabel, "Zoom level"), IconButton(Symbol.ZoomIn, "Zoom in", () => Zoom(scroll.ZoomFactor * 1.25f)),
            Btn("Fit", () => Zoom(1)));
        foreach (var group in new[] { pens, edits, paging, zoom }) group.Spacing = 2;
        var bar = Tools();
        if (referenceStart != null)
        {
            var referenceTools = new DropDownButton
            {
                Content = new SymbolIcon(Symbol.Edit),
                Flyout = toolFlyout = new Flyout { Content = Column(tools, pens, edits, zoom) }
            };
            bar.Children.Add(Named(referenceTools, "Reference slide tools"));
            bar.Children.Add(paging);
        }
        else
            foreach (var group in new[] { tools, pens, edits, paging, zoom }) bar.Children.Add(group);
        void PageLabel() => navigate.Content = $"{(Book.IsNotebook ? "Page" : referenceStart == null ? "Slide" : "Reference")} {current} / {pages.Count}";
        updatePageLabel = PageLabel;
        PageLabel();
        FrameworkElement content = scroll;
        if (Book.IsNotebook)
        {
            bar.Children.Add(IconButton(Symbol.Add, "Add note page", () =>
            {
                AddBlankPage();
                Go(pages.Count);
                Save();
            }));
            content = await ReferencePane(bar);
        }
        else
        {
            var linkButton = new Button { Content = new SymbolIcon(Symbol.Link) };
            linkButton.Click += (_, _) => PageLinks(linkButton, current);
            bar.Children.Add(Named(linkButton, "Page links"));
        }
        var head = referenceStart != null ? Column(bar) : Book.IsNotebook ? Column(header) : Column(header, bar);
        head.Spacing = 5;
        Root = Sections(head, content);
        // Pane-wide shortcuts stay active without creating a tooltip over the paper.
        Root.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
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
            if (referenceStart is int target)
                Go(target);
            else
            {
                scroll.ChangeView(saved.Left, saved.Offset, saved.Zoom, true);
                if (saved.Offset == 0 && saved.Page > 1)
                    Go(saved.Page);
            }
            restored = true;
            Queue();
            _ = DetectBuilds();
        };
        void Key(VirtualKey k, VirtualKeyModifiers mods, Action action)
        {
            var a = new KeyboardAccelerator { Key = k, Modifiers = mods };
            a.Invoked += (_, e) =>
            {
                // The reference viewer and the notebook share one window. Route the
                // shortcut only to the pane containing keyboard focus.
                if (Root.XamlRoot == null) return;
                var focused = FocusManager.GetFocusedElement(Root.XamlRoot) as DependencyObject;
                bool inside = false;
                while (focused != null)
                {
                    if (focused is TextBox || focused == referenceEditor?.Root) return;
                    if ((k == VirtualKey.Left || k == VirtualKey.Right) && focused is Thumb or NumberBox or ListView)
                        return;
                    if (focused == Root) { inside = true; break; }
                    focused = VisualTreeHelper.GetParent(focused);
                }
                if (referenceStart.HasValue && !inside) return;
                action();
                e.Handled = true;
            };
            Root.KeyboardAccelerators.Add(a);
        }
        Key(VirtualKey.Z, VirtualKeyModifiers.Control, () => History(false));
        Key(VirtualKey.Y, VirtualKeyModifiers.Control, () => History(true));
        Key(VirtualKey.T, VirtualKeyModifiers.Control, () => SelectTool("Text"));
        Key(VirtualKey.P, VirtualKeyModifiers.Control, () => SelectTool("Pen"));
        Key(VirtualKey.E, VirtualKeyModifiers.Control, () => SelectTool("Eraser"));
        Key(VirtualKey.Right, 0, () => Step(1));
        Key(VirtualKey.Left, 0, () => Step(-1));
        Key(VirtualKey.PageDown, 0, () => Step(1));
        Key(VirtualKey.PageUp, 0, () => Step(-1));
    }

    internal bool IsReference => referenceStart.HasValue;

    internal Windows.Foundation.Rect RollBounds(FrameworkElement frame)
    {
        var origin = scroll.TransformToVisual(frame).TransformPoint(new(0, 0));
        var visible = new Windows.Foundation.Rect(origin.X, origin.Y,
            scroll.ActualWidth / scroll.ZoomFactor, scroll.ActualHeight / scroll.ZoomFactor);
        visible.Intersect(new(0, 0, frame.Width, frame.Height));
        return visible.IsEmpty ? new(0, 0, frame.Width, frame.Height) : visible;
    }

    private void SelectTool(string name)
    {
        TextPage?.FinishText(true);
        Tool = name;
        foreach (var (label, button) in toolButtons)
            button.IsChecked = label == name;
        foreach (var page in pages) page.UpdateTool();
        toolFlyout?.Hide();
    }

    internal void SaveText()
    {
        TextPage?.FinishText(true);
        referenceEditor?.SaveText();
    }

    private Action? updatePageLabel;

    private void AddBlankPage()
    {
        Append(pages.Count + 1);
        jump.Maximum = pages.Count;
        count.Text = "/ " + pages.Count;
        SizePages();
        updatePageLabel?.Invoke();
        Queue();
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
                if (visible.Count == 0)
                    return;
                if (scroll.ScrollableHeight > 0 && Math.Abs(scroll.ScrollableHeight - scroll.VerticalOffset) < 1)
                    nearest = pages.Last(p => p.Frame.Visibility == Visibility.Visible).Number;
                SetCurrent(nearest);
                updatePageLabel?.Invoke();
                zoomLabel.Text = $"{Math.Round(z * 100)}%";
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

    private int activePenContacts;

    internal void BeginPenContact()
    {
        // ScrollViewer otherwise takes capture when a pen moves past the pan threshold.
        if (++activePenContacts == 1)
            roll.ManipulationMode &= ~ManipulationModes.System;
    }

    internal void EndPenContact()
    {
        if (--activePenContacts == 0)
            roll.ManipulationMode |= ManipulationModes.System;
    }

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
        SetCurrent(page);
        updatePageLabel?.Invoke();
        Queue();
    }

    private void SetCurrent(int page)
    {
        if (current == page) return;
        current = page;
        followReference?.Invoke(page);
        pageChanged?.Invoke(page);
    }

    private void History(bool redo)
    {
        TextPage?.FinishText(true);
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
        UpdateHistory();
        if (Book.IsNotebook && annotated.Contains(page) && page == pages.Count)
        {
            AddBlankPage();
            Save();
        }
        if (Book.IsNotebook && reference > 0 && Host.Db.Reference(Id, page) == null)
            Host.Db.Reference(Id, page, reference);
    }

    private void ListPages() => pageList.ItemsSource = pages
        .Where(p => p.Frame.Visibility == Visibility.Visible && (onlyMarked.IsChecked != true || annotated.Contains(p.Number)))
        .Select(p => new PageChoice(p.Number, annotated.Contains(p.Number))).ToList();

    private void Step(int direction)
    {
        if (onlyMarked.IsChecked != true) { Go(current + direction); return; }
        var next = direction > 0
            ? annotated.Where(n => n > current).DefaultIfEmpty(current).Min()
            : annotated.Where(n => n < current).DefaultIfEmpty(current).Max();
        Go(next);
    }

    private void Marked()
    {
        onlyMarked.IsEnabled = annotated.Count > 0;
        if (annotated.Count == 0) onlyMarked.IsChecked = false;
        if (pageMenu.IsOpen) ListPages();
    }

    private void UpdateHistory()
    {
        undo.IsEnabled = Host.Db.HasHistory(Id, false);
        redo.IsEnabled = Host.Db.HasHistory(Id, true);
    }

    private Material? Preferred() => Host.DefaultDeck(Talk);

    private async Task<FrameworkElement> ReferencePane(ActionPanel notebookTools)
    {
        var notes = Sections(notebookTools, scroll);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(notes, "Talk notebook");
        var m = Preferred();
        if (m == null)
        {
            reference = 0;
            return notes;
        }
        notebookTools.Children.Insert(0, Caption("Notebook"));
        var b = Book with { Deck = m.Url };
        var cached = Host.Db.CachePath(b);
        if (!File.Exists(cached))
        {
            reference = 0;
            return Sections(
                Btn("Load reference slides", () => Host.LoadReference(this, m)),
                notes
            );
        }
        reference = Host.Db.Reference(Id, saved.Page) ?? Host.Db.View(Host.Db.Open(b)).Page;
        referenceEditor = new Workspace(Host, b, Talk, m, cached, reference);
        await referenceEditor.Initialize();
        reference = Math.Clamp(reference, 1, referenceEditor.pages.Count);
        referenceEditor.pageChanged = slide =>
        {
            reference = slide;
            if (restored && !disposed)
                Host.Db.Reference(Id, current, slide);
        };
        followReference = page =>
        {
            if (Host.Db.Reference(Id, page) is int stored)
                referenceEditor.Go(stored);
        };
        var grid = new Grid();
        var left = referenceEditor.Root;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(left, "Reference slides");
        var drag = Named(new Thumb
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            IsTabStop = true,
        }, "Resize reference slide and notes");
        bool stacked = false;
        double fraction = Math.Clamp(Host.Db.Setting<double?>("referenceFraction") ?? .45, .2, .8);
        void Place()
        {
            var first = new GridLength(fraction, GridUnitType.Star);
            var second = new GridLength(1 - fraction, GridUnitType.Star);
            grid.RowDefinitions.Clear();
            grid.ColumnDefinitions.Clear();
            Grid.SetRow(drag, stacked ? 1 : 0);
            Grid.SetRow(notes, stacked ? 2 : 0);
            Grid.SetColumn(drag, stacked ? 0 : 1);
            Grid.SetColumn(notes, stacked ? 0 : 2);
            foreach (var length in new[] { first, new GridLength(8), second })
            {
                if (stacked)
                    grid.RowDefinitions.Add(new() { Height = length });
                else
                    grid.ColumnDefinitions.Add(new() { Width = length });
            }
        }
        void Adjust(double delta)
        {
            fraction = Math.Clamp(fraction + delta, .2, .8);
            Place();
        }
        drag.DragDelta += (_, e) => Adjust(stacked ? e.VerticalChange / Math.Max(1, grid.ActualHeight)
            : e.HorizontalChange / Math.Max(1, grid.ActualWidth));
        drag.DragCompleted += (_, _) => Host.Db.Setting("referenceFraction", fraction);
        drag.KeyDown += (_, e) =>
        {
            if (e.Key is not (VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down))
                return;
            Adjust(e.Key is VirtualKey.Left or VirtualKey.Up ? -.05 : .05);
            Host.Db.Setting("referenceFraction", fraction);
            e.Handled = true;
        };
        Place();
        grid.SizeChanged += (_, e) =>
        {
            bool portrait = e.NewSize.Width < 560 || e.NewSize.Width < e.NewSize.Height;
            if (stacked == portrait)
                return;
            stacked = portrait;
            Place();
        };
        grid.Children.Add(left);
        grid.Children.Add(drag);
        grid.Children.Add(notes);
        return grid;
    }

    public void Dispose()
    {
        if (disposed)
            return;
        SaveText();
        Save();
        disposed = true;
        update.Stop();
        Host.PreferencesChanged -= syncPen;
        foreach (var p in pages)
            p.Release();
        referenceEditor?.Dispose();
        links?.Dispose();
        pdf = null;
    }
}
