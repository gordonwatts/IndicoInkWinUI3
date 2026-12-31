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
    private Action? pageChanged;
    internal readonly NotebookRuns Runs = new();
    internal NotebookAnchor? RequestedTag { get; init; }
    private bool exactReferenceStart;
    private int? selectedSlide;
    private Action? syncPreferences;
    private readonly DropDownButton colors = new();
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
    private readonly Border undoTarget = new() { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
    private Action<int>? followReference;
    private readonly TextBlock count = Label("");
    private readonly Dictionary<string, ToggleButton> toolButtons = [];
    private Flyout? toolFlyout;
    private DropDownButton? referenceTools;
    internal SlidePage? TextPage { get; set; }
    private readonly HashSet<int> annotated;
    private readonly ListView pageList = new()
    {
        IsItemClickEnabled = true, SelectionMode = ListViewSelectionMode.None, MaxHeight = 220, MinWidth = 180,
    };
    private readonly Flyout pageMenu = new();
    private ListView? slideList;
    private Grid? toolbarSlot;
    private FrameworkElement? readerHeading;
    private Action<bool>? placeDrawingTools;
    private Visibility previousTools;
    private (int Page, double Fraction)? presentationAnchor;
    private bool fullscreen;
    private readonly StackPanel emptySlides = Column(Caption("No annotated slides yet."));
    private SlideFilter Filter => new(!Book.IsNotebook && onlyMarked.IsChecked == true, annotated);
    private bool Empty => Filter.Enabled && annotated.Count == 0;
    private Action? dismissTools;
    private double PageStart => toolbarSlot is { Visibility: Visibility.Visible }
        ? toolbarSlot.ActualHeight + roll.Spacing : 0;
    private int[] listedSlides = [];
    private bool syncingNavigator;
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
    private int current = 1;
    private readonly ViewState saved;
    internal FrameworkElement Root { get; private set; } = null!;
    internal string Tool { get; private set; } = "Pen";
    private PenSettings Pen => Host.Prefs.PenFor(Book);
    internal string Color => Host.Prefs.Colors[Pen.ColorIndex];
    internal float Thickness => Pen.Thickness;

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

    public async Task Initialize(PdfDocument? openedReference = null)
    {
        if (path != null)
            pdf = openedReference ?? await Slides.Open(path);
        int n = pdf == null ? Math.Max(saved.Pages, annotated.DefaultIfEmpty(0).Max() + 1) : (int)pdf.PageCount;
        // Keep orphaned marks in storage for export, never remap them to the last slide.
        var missingPages = pdf != null && annotated.RemoveWhere(p => !Slides.HasPage(pdf, p)) > 0;
        for (int i = 1; i <= n; i++)
        {
            Append(i);
            if (i % 32 == 0) await Task.Yield();
        }
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(scroll, "SlideRoll");
        scroll.Content = roll;
        scroll.Background = (Brush)Application.Current.Resources["SystemControlBackgroundChromeMediumLowBrush"];
        count.Text = "/ " + n;
        jump.Maximum = n;
        var palette = new MenuFlyout();
        colors.Flyout = palette;
        for (var i = 0; i < Host.Prefs.Colors.Length; i++)
        {
            var slot = i;
            var hex = Host.Prefs.Colors[i];
            var choice = new ToggleMenuFlyoutItem
            {
                Text = ColorName(hex),
                Icon = new PathIcon
                {
                    Data = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, 16, 16) },
                    Foreground = new SolidColorBrush(InkColor(hex)),
                },
                IsChecked = i == Pen.ColorIndex,
            };
            choice.Click += (_, _) =>
            {
                Host.Prefs = Host.Prefs.WithPen(Book, Pen with { ColorIndex = slot });
                Host.SavePrefs();
            };
            palette.Items.Add(choice);
        }
        var thicknessMenu = new Flyout();
        var width = Named(new DropDownButton { Flyout = thicknessMenu }, "Pen thickness");
        FrameworkElement StrokeSample(float size) => new Microsoft.UI.Xaml.Shapes.Rectangle
        {
            Width = 20, Height = size, RadiusX = size / 2, RadiusY = size / 2,
            Fill = (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"], VerticalAlignment = VerticalAlignment.Center,
        };
        var customWidth = new NumberBox
        {
            Header = "Custom thickness",
            Minimum = .5,
            Maximum = 16,
            Value = Thickness,
            SmallChange = .5,
            Width = 95,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
        };
        var widths = Column();
        widths.Spacing = 0;
        var presets = new Dictionary<float, RadioButton>();
        foreach (float size in new float[] { .5f, 1, 2, 4, 8, 16 })
        {
            var preset = Named(new RadioButton { Content = Row(StrokeSample(size), Label($"{size:g} px")) }, $"{size:g} px");
            preset.Click += (_, _) =>
            {
                customWidth.Value = size;
                thicknessMenu.Hide();
            };
            presets.Add(size, preset);
            widths.Children.Add(preset);
        }
        widths.Children.Add(customWidth);
        thicknessMenu.Content = widths;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(jump, "Page number");
        customWidth.ValueChanged += (_, e) =>
        {
            if (double.IsFinite(e.NewValue) && (float)e.NewValue != Thickness)
            {
                Host.Prefs = Host.Prefs.WithPen(Book, Pen with { Thickness = (float)e.NewValue });
                Host.SavePrefs();
            }
        };
        bool? displayedFilter = null;
        syncPreferences = () =>
        {
            colors.Content = Swatch(Color);
            UpdateColorLabel();
            width.Content = StrokeSample(Thickness);
            ToolTipService.SetToolTip(width, $"Pen thickness · {Thickness:g} px");
            customWidth.Value = Thickness;
            foreach (var (size, preset) in presets) preset.IsChecked = size == Thickness;
            for (int i = 0; i < palette.Items.Count; i++)
                ((ToggleMenuFlyoutItem)palette.Items[i]).IsChecked = i == Pen.ColorIndex;
            bool filter = Book.IsNotebook ? Host.Prefs.NotebookListAnnotatedOnly : Host.Prefs.AnnotatedOnly;
            if (displayedFilter != filter)
            {
                displayedFilter = onlyMarked.IsChecked = filter;
                if (Book.IsNotebook) Marked();
                else ApplyBuilds();
            }
        };
        Host.PreferencesChanged += syncPreferences;
        syncPreferences();
        Marked();
        pageList.ItemClick += (_, e) =>
        {
            var choice = (PageChoice)e.ClickedItem;
            pageMenu.Hide();
            Go(choice.Number, animate: !Filter.Enabled && !IsReference);
        };
        pageMenu.Opening += (_, _) => ListPages();
        jump.ValueChanged += (_, e) =>
        {
            if (!positionUpdate && double.IsFinite(e.NewValue))
                Jump((int)e.NewValue);
        };
        var heading = Label(Talk.Title, 18);
        static void SizeCommand(Control button, double? width = null)
        {
            button.Height = button.MinHeight = 44;
            if (width.HasValue) button.Width = button.MinWidth = width.Value;
            button.Padding = new Thickness(width == 44 ? 0 : 10, 0, width == 44 ? 0 : 10, 0);
            button.HorizontalContentAlignment = HorizontalAlignment.Center;
            button.VerticalContentAlignment = VerticalAlignment.Center;
            button.VerticalAlignment = VerticalAlignment.Center;
        }
        heading.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        heading.TextTrimming = TextTrimming.CharacterEllipsis;
        heading.MaxLines = 2;
        ToolTipService.SetToolTip(heading, Talk.Title);
        var actions = Tools();
        var enterFull = Named(Btn("Full screen", Host.ToggleFullscreen), "Full screen");
        ToolTipService.SetToolTip(enterFull, "Full screen (F11)");
        actions.Children.Add(enterFull);
        if (!Book.IsNotebook || Preferred() != null)
            actions.Children.Add(Btn(Book.IsNotebook ? "Open slides" : "Notebook",
                () => Host.SwitchWorkspace(Talk, Book.IsNotebook ? Preferred() : null)));
        if (material != null && referenceStart == null && Host.Db.AnnotatedVersions(Book).Any(v => v != Book))
            actions.Children.Add(Btn("Open marked-up version", () => Host.ShowMarked(Talk, material, Book)));
        var export = Btn("Export talk notes…", () => Host.ExportTalk(Talk));
        ToolTipService.SetToolTip(export, "Save this talk’s annotated slides and notebook pages as Markdown");
        actions.Children.Add(export);
        var extra = new List<MenuFlyoutItemBase> { Command("Copy talk URL", () => Host.Copy(Talk.Url)) };
        if (material != null)
            extra.Add(Command("Copy slide URL", () => Host.Copy(material.Url)));
        extra.Add(Command("Full screen (F11)", Host.ToggleFullscreen));
        actions.Children.Add(More("Talk actions", extra.ToArray()));
        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var back = Row(IconButton(Symbol.Back, Host.ReaderBackLabel, Host.BackToAgenda));
        header.Children.Add(back);
        Grid.SetColumn(heading, 1);
        if (material != null && Talk.Materials.Count(m => m.IsSlide) > 1)
        {
            var selector = Host.DeckPicker(Talk, material, material.Title);
            SizeCommand(selector);
            var identity = Column(heading, selector);
            identity.Spacing = 0;
            Grid.SetColumn(identity, 1);
            header.Children.Add(identity);
        }
        else
            header.Children.Add(heading);
        Grid.SetColumn(actions, 2);
        header.Children.Add(actions);
        back.Spacing = 4;
        back.VerticalAlignment = actions.VerticalAlignment = VerticalAlignment.Center;
        SizeCommand((Button)back.Children[0], 44);
        foreach (Button action in actions.Children)
            SizeCommand(action, action.Content is SymbolIcon ? 44 : null);
        header.RowSpacing = 4;
        header.RowDefinitions.Add(new() { Height = GridLength.Auto });
        header.RowDefinitions.Add(new() { Height = GridLength.Auto });
        header.SizeChanged += (_, e) =>
        {
            bool stacked = e.NewSize.Width < 720;
            Grid.SetColumn(actions, stacked ? 0 : header.ColumnDefinitions.Count - 1);
            Grid.SetColumnSpan(actions, stacked ? header.ColumnDefinitions.Count : 1);
            Grid.SetRow(actions, stacked ? 1 : 0);
            actions.MaxWidth = Math.Max(1, e.NewSize.Width - (stacked ? 0 : 290));
        };

        var navigate = new Button { Content = "Pages" };
        var first = IconButton(Symbol.Home, "First page", () =>
        {
            if (Filter.Select(1) is int target) Jump(target);
        });
        var navigation = Column(Tools(first, jump, count));
        void SetFilter(bool enabled)
        {
            displayedFilter = null;
            Host.Prefs = Book.IsNotebook
                ? Host.Prefs with { NotebookListAnnotatedOnly = enabled }
                : Host.Prefs with { AnnotatedOnly = enabled };
            Host.SavePrefs();
        }
        onlyMarked.Click += (_, _) => SetFilter(onlyMarked.IsChecked == true);
        if (IsReference) onlyMarked.Content = "Annotated only";
        if (!Book.IsNotebook)
        {
            emptySlides.HorizontalAlignment = HorizontalAlignment.Center;
            emptySlides.VerticalAlignment = VerticalAlignment.Center;
            emptySlides.Children.Add(Btn("Show all slides", () => SetFilter(false)));
        }
        if (Book.IsNotebook || IsReference) navigation.Children.Add(onlyMarked);
        if (missingPages)
            navigation.Children.Add(Caption("Some notes refer to slides outside this PDF. Export talk notes to recover them."));
        navigation.Children.Add(Named(pageList, "Page navigator"));
        pageMenu.Content = navigation;
        navigate.Flyout = pageMenu;
        undo = IconButton(Symbol.Undo, "Undo", () => History(false));
        redo = IconButton(Symbol.Redo, "Redo", () => History(true));
        // Disabled buttons do not reliably receive pointer events.
        undoTarget.Child = undo;
        ToolTipService.SetToolTip(redo, "Redo (Ctrl+Y)");
        UpdateHistory();
        var tools = Row();
        foreach (string name in new[] { "Pen", "Text", "Eraser", "Pan" })
        {
            var button = Named(new ToggleButton { Content = name, IsChecked = name == Tool },
                referenceStart.HasValue ? "Reference " + name : name);
            ToolTipService.SetToolTip(button, name switch
            {
                "Pen" => "Draw with pen or mouse · Swipe to scroll, pinch to zoom",
                "Text" => "Text (Ctrl+T) · Tap to type, swipe to scroll",
                _ => name
            });
            button.Click += (_, _) => SelectTool(name);
            toolButtons.Add(name, button);
            tools.Children.Add(button);
        }
        tools.Spacing = 2;
        var pens = Row(colors, width);
        var edits = Row(undoTarget, redo);
        var previous = IconButton(Symbol.Back, IsReference ? "Previous reference slide" : "Previous page", () => Step(-1));
        var next = IconButton(Symbol.Forward, IsReference ? "Next reference slide" : "Next page", () => Step(1));
        var paging = Row(previous, navigate, next);
        var zoom = Row(IconButton(Symbol.ZoomOut, "Zoom out", () => Zoom(scroll.ZoomFactor / 1.25f)),
            Named(zoomLabel, "Zoom level"), IconButton(Symbol.ZoomIn, "Zoom in", () => Zoom(scroll.ZoomFactor * 1.25f)),
            Btn("Fit", () => Zoom(1)));
        foreach (var group in new[] { pens, edits, paging, zoom }) group.Spacing = 2;
        var bar = Tools();
        if (referenceStart != null)
        {
            referenceTools = new DropDownButton
            {
                Content = Tool,
                Flyout = toolFlyout = new Flyout { Content = Column(tools, pens, edits, zoom) }
            };
            var title = Label(material?.Title ?? "Reference slides", 15);
            title.MaxWidth = 220;
            title.MaxLines = 1;
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            ToolTipService.SetToolTip(title, title.Text);
            bar.Children.Add(Column(title, Caption(Book.Version is { Length: >= 10 } hash
                ? $"Reference · {hash[..10]}" : "Reference")));
            bar.Children.Add(Named(referenceTools, "Reference slide tools"));
            bar.Children.Add(paging);
        }
        else if (Book.IsNotebook)
            foreach (var group in new[] { tools, pens, edits, paging, zoom }) bar.Children.Add(group);
        else
            foreach (var group in new[] { edits, paging, zoom }) bar.Children.Add(group);
        if (!Book.IsNotebook)
        {
            allPages.IsChecked = saved.ShowBuilds;
            ToolTipService.SetToolTip(allPages, "Show incremental slides in this PDF. Annotated and current slides stay visible.");
            allPages.Click += (_, _) =>
            {
                ApplyBuilds();
                Save();
            };
            bar.Children.Insert(bar.Children.IndexOf(paging) + 1, allPages);
        }
        var showAll = Btn("Show all slides", () => SetFilter(false));
        if (!Book.IsNotebook) navigation.Children.Insert(1, showAll);
        var linkButton = new Button { Content = new SymbolIcon(Symbol.Link) };
        void PageLabel()
        {
            showAll.Visibility = Filter.Enabled ? Visibility.Visible : Visibility.Collapsed;
            first.IsEnabled = linkButton.IsEnabled = !Empty;
            jump.Visibility = count.Visibility = Filter.Enabled ? Visibility.Collapsed : Visibility.Visible;
            var label = $"{(Book.IsNotebook ? "Page" : IsReference ? "Reference" : "Slide")} {current} / {pages.Count}";
            if (Empty) label = "No slides to show";
            navigate.Content = Filter.Enabled && annotated.Contains(current) ? label + " · Annotated" : label;
            Named(navigate, label);
            previous.IsEnabled = StepTarget(-1).HasValue;
            next.IsEnabled = StepTarget(1).HasValue;
        }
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
            linkButton.Click += (_, _) => PageLinks(linkButton, current);
            bar.Children.Add(Named(linkButton, "Page links"));
        }
        var referenceCommands = IsReference ? Scroll(Surface(bar, 6)) : null;
        var head = referenceCommands != null ? Column(referenceCommands) : Column(header);
        if (!Book.IsNotebook && !IsReference)
        {
            foreach (var (name, glyph) in new[] { ("Pen", "\uE76D"), ("Text", "\uE8D2"), ("Eraser", "\uE75C"), ("Pan", "\uE7C2") })
            {
                var button = toolButtons[name];
                button.Content = new FontIcon { Glyph = glyph, FontSize = 16 };
                SizeCommand(button, 44);
            }
            SizeCommand(colors, 72);
            SizeCommand(width, 72);
            var drawing = Row(tools, pens);
            drawing.Spacing = tools.Spacing = pens.Spacing = 4;
            // Keep the opaque backing over slides in full screen, without adding
            // a card frame or extra height around the 44 DIP header controls.
            var strip = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
            };
            strip.Children.Add(drawing);
            header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            Grid.SetColumn(actions, 3);
            Grid.SetColumn(strip, 2);
            header.Children.Add(strip);
            header.RowDefinitions.Add(new() { Height = GridLength.Auto });
            header.SizeChanged += (_, e) =>
            {
                bool narrow = e.NewSize.Width < 1100;
                Grid.SetColumn(strip, narrow ? 0 : 2);
                Grid.SetRow(strip, narrow ? 2 : 0);
                Grid.SetColumnSpan(strip, narrow ? 4 : 1);
            };
            var reading = ReadingPane(bar, back, out var toggleTools);
            SizeCommand((Button)back.Children[1]);
            var fullTools = FullscreenAction(Named(Btn("Tools", toggleTools), "Full screen slide tools"));
            fullTools.Margin = new Thickness(0, 0, 52, 0);
            content = reading;
            if (path == null)
            {
                // Full screen hides the title and moves the pen strip into the
                // reading pane. Keep the missing PDF notice visible below both.
                var warning = Label("Original PDF unavailable. Showing saved ink and text only.");
                warning.Margin = new Thickness(8, 4, 8, 4);
                var pane = new Grid();
                pane.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
                pane.RowDefinitions.Add(new() { Height = GridLength.Auto });
                pane.Children.Add(reading);
                Grid.SetRow(warning, 1);
                pane.Children.Add(warning);
                content = pane;
            }
            placeDrawingTools = full =>
            {
                strip.Style = full ? UiStyle("PageSurface") : null;
                strip.VerticalAlignment = full ? VerticalAlignment.Top : VerticalAlignment.Center;
                if (full)
                {
                    header.Children.Remove(strip);
                    reading.Children.Add(strip);
                    reading.Children.Add(fullTools);
                }
                else
                {
                    reading.Children.Remove(fullTools);
                    reading.Children.Remove(strip);
                    header.Children.Add(strip);
                }
            };
        }
        if (IsReference)
        {
            var pane = new Grid();
            pane.Children.Add(scroll);
            pane.Children.Add(emptySlides);
            content = pane;
        }
        head.Spacing = 5;
        if (!IsReference)
            head.Children.Add(Host.TalkSyncWarning(Book.Event, Talk));
        var layout = Sections(head, content);
        if (referenceCommands != null) ReservePaper(layout, referenceCommands);
        layout.RowSpacing = 0;
        head.Margin = new Thickness(3, 1, 3, 1);
        readerHeading = head;
        Root = layout;
        AttachEraserFeedback(layout);
        if (IsReference)
            layout.Loaded += (_, _) => ShowReferencePenHint(layout);
        // Pane-wide shortcuts stay active without creating a tooltip over the paper.
        Root.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        scroll.SizeChanged += (_, _) =>
        {
            SizePages();
            TextPage?.RefitEditor();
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
            {
                if (exactReferenceStart) OpenReference(target);
                else if (Filter.Select(target) is int visible) Go(visible);
            }
            else
            {
                int requested = Math.Clamp(saved.Page, 1, pages.Count);
                int page = Filter.Select(requested) ?? requested;
                var offset = saved.Offset > 0 ? saved.Offset + PageStart * saved.Zoom : 0;
                if (Empty || page != requested)
                    offset = Empty ? 0 : PageTop(page) * saved.Zoom;
                else if (saved.PageOffsetFraction is double fraction)
                    offset = (PageTop(page) + fraction * pages[page - 1].Frame.Height) * saved.Zoom;
                else if (saved.Offset == 0 && page > 1)
                    offset = PageTop(page) * saved.Zoom;
                SetCurrent(page);
                scroll.ChangeView(saved.Left, Math.Max(0, offset), saved.Zoom, true);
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

    private async void ShowReferencePenHint(Grid layout)
    {
        if (disposed || Host.Prefs.ReferencePenHintShown) return;
        var hint = new Border
        {
            Child = Caption("Marks you make on the slide also appear in the slide reader. Your notebook and slides remember separate pens."),
            Style = UiStyle("ReaderToolsSurface"),
            IsHitTestVisible = false,
            Padding = new Thickness(12),
            Margin = new Thickness(8),
            MaxWidth = 420,
            VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        Grid.SetRow(hint, 1);
        layout.Children.Add(hint);
        Host.Prefs = Host.Prefs with { ReferencePenHintShown = true };
        Host.SavePrefs();
        await Task.Delay(TimeSpan.FromSeconds(8));
        if (!disposed) layout.Children.Remove(hint);
    }

    internal bool IsReference => referenceStart.HasValue;

    internal double EditorViewportHeight => scroll.ViewportHeight / scroll.ZoomFactor;

    internal Windows.Foundation.Rect RollBounds(FrameworkElement frame)
    {
        var origin = scroll.TransformToVisual(frame).TransformPoint(new(0, 0));
        var visible = new Windows.Foundation.Rect(origin.X, origin.Y,
            scroll.ActualWidth / scroll.ZoomFactor, scroll.ActualHeight / scroll.ZoomFactor);
        visible.Intersect(new(0, 0, frame.Width, frame.Height));
        return visible.IsEmpty ? new(0, 0, frame.Width, frame.Height) : visible;
    }

    private void UpdateColorLabel()
    {
        var label = Tool switch { "Pen" => "Pen color", "Text" => "Text note color", _ => "Annotation color" };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(colors, label);
        ToolTipService.SetToolTip(colors, label + " · " + ColorName(Color));
    }

    private void SelectTool(string name)
    {
        TextPage?.FinishText(true);
        Tool = name;
        UpdateColorLabel();
        UpdateToolIndicator();
        foreach (var page in pages) page.UpdateTool();
        toolFlyout?.Hide();
    }

    private uint? eraserPointer;

    private void UpdateToolIndicator()
    {
        var indicated = eraserPointer.HasValue ? "Eraser" : Tool;
        foreach (var (label, button) in toolButtons)
            button.IsChecked = label == indicated;
        if (referenceTools != null) referenceTools.Content = indicated;
    }

    private void AttachEraserFeedback(Grid layout)
    {
        // Keep the icon outside the zooming roll and offset it from the tip so
        // the target remains visible at every zoom level.
        var position = new TranslateTransform();
        var badge = new Border
        {
            Child = new FontIcon { Glyph = "\uE75C", FontSize = 16 },
            Background = (Brush)Application.Current.Resources["SolidBackgroundFillColorBaseBrush"],
            BorderBrush = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5),
            Width = 24, Height = 24, HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top, RenderTransform = position,
            IsHitTestVisible = false, Visibility = Visibility.Collapsed
        };
        Grid.SetRowSpan(badge, 2);
        layout.Children.Add(badge);

        void Clear()
        {
            if (eraserPointer == null) return;
            eraserPointer = null;
            badge.Visibility = Visibility.Collapsed;
            UpdateToolIndicator();
        }
        void Leave(object sender, PointerRoutedEventArgs e)
        {
            if (e.Pointer.PointerId == eraserPointer) Clear();
        }
        void Track(object sender, PointerRoutedEventArgs e)
        {
            if (e.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Pen) return;
            var point = e.GetCurrentPoint(layout);
            if (!point.Properties.IsInRange || !SlidePage.IsEraser(point) ||
                (PageStart > 0 && e.GetCurrentPoint(roll).Position.Y < PageStart))
            {
                Leave(sender, e);
                return;
            }
            position.X = point.Position.X + (point.Position.X + 32 > layout.ActualWidth ? -32 : 8);
            position.Y = point.Position.Y + (point.Position.Y < 32 ? 8 : -32);
            if (eraserPointer == e.Pointer.PointerId) return;
            eraserPointer = e.Pointer.PointerId;
            badge.Visibility = Visibility.Visible;
            UpdateToolIndicator();
        }

        // Ink, links and note cards can handle the event before it reaches the roll.
        foreach (var routed in new[] { UIElement.PointerEnteredEvent, UIElement.PointerMovedEvent,
            UIElement.PointerPressedEvent, UIElement.PointerReleasedEvent })
            roll.AddHandler(routed, new PointerEventHandler(Track), true);
        roll.PointerExited += Leave;
        roll.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(Leave), true);
        roll.Unloaded += (_, _) => Clear();
    }

    internal void SaveText()
    {
        TextPage?.FinishText(true);
        referenceEditor?.SaveText();
    }

    internal void SavePosition()
    {
        if (disposed) return;
        foreach (var page in pages) page.FinishPointer();
        SaveText();
        referenceEditor?.SavePosition();
        Save();
    }

    // Navigation must not discard a stroke started during a slow final save.
    // Only gate input when leaving the paper, never for ordinary pen-up saves.
    internal async Task<bool> FinishReading()
    {
        Root.IsHitTestVisible = false;
        try
        {
            SavePosition();
            return await Host.Writes.Flush();
        }
        finally { Root.IsHitTestVisible = true; }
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
        roll.Children.Add(item.Surface);
    }

    private void SizePages()
    {
        var w = Math.Max(1, scroll.ActualWidth - (Book.IsNotebook ? SlidePage.MarginWidth : 0));
        double? anchor = restored && pages.Count > 0 && pages[0].Frame.Width != w
            && scroll.VerticalOffset > 0 ? PageFraction() : null;
        if (toolbarSlot != null) toolbarSlot.Width = w;
        foreach (var p in pages)
            p.Size(w);
        if (anchor is double fraction)
        {
            roll.UpdateLayout();
            var y = PageTop(current) + fraction * pages[current - 1].Frame.Height;
            scroll.ChangeView(null, Math.Max(0, y * scroll.ZoomFactor), null, true);
        }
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
                // Presenter and viewport size changes can arrive in separate
                // layout passes. Use the final wrapped toolbar height.
                if (presentationAnchor is { } anchor)
                {
                    presentationAnchor = null;
                    if (anchor.Page == current)
                    {
                        Root.UpdateLayout();
                        var anchorTop = PageTop(current) + anchor.Fraction * pages[current - 1].Frame.Height;
                        scroll.ChangeView(null, Math.Max(0, anchorTop * scroll.ZoomFactor), null, true);
                        // ChangeView updates VerticalOffset asynchronously. Wait for the
                        // next pass before deciding whether the reader left a hidden build.
                        Queue();
                        return;
                    }
                }
                var z = scroll.ZoomFactor;
                var top = scroll.VerticalOffset / z;
                var viewport = scroll.ViewportHeight / z;
                if (viewport <= 0)
                    return;
                var visible = new List<SlidePage>();
                double y = PageStart;
                int nearest = 0;
                foreach (var p in pages)
                {
                    if (p.Frame.Visibility == Visibility.Collapsed)
                        continue;
                    var end = y + p.Frame.Height;
                    if (nearest == 0 || y <= top + viewport * .22)
                        nearest = p.Number;
                    if (end >= top - viewport * .65 && y <= top + viewport * 1.65)
                        visible.Add(p);
                    else
                        p.Release();
                    y = end + roll.Spacing;
                }
                if (visible.Count == 0)
                {
                    if (buildsPending && !pages.Any(p => p.HasPointer)) ApplyBuilds();
                    return;
                }
                if (scroll.ScrollableHeight > 0 && Math.Abs(scroll.ScrollableHeight - scroll.VerticalOffset) < 1)
                    nearest = pages.Last(p => p.Frame.Visibility == Visibility.Visible).Number;
                // Near the end several short slides can share a scroll position.
                // Keep an explicit destination until the user leaves that position.
                if (selectedSlide is int selected)
                {
                    var destination = Math.Min(scroll.ScrollableHeight, PageTop(selected) * z);
                    if (Math.Abs(scroll.VerticalOffset - destination) < 1 &&
                        pages[selected - 1].Frame.Visibility == Visibility.Visible)
                        nearest = selected;
                    else selectedSlide = null;
                }
                bool leavingBuild = current != nearest && BuildVisibility.Filters(current);
                SetCurrent(nearest);
                if (leavingBuild || buildsPending) ApplyBuilds();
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
        if (restored && !disposed && !Empty)
        {
            var view = new ViewState(
                current,
                scroll.ZoomFactor,
                Math.Max(0, scroll.VerticalOffset - PageStart * scroll.ZoomFactor),
                scroll.HorizontalOffset,
                pages.Count,
                scroll.VerticalOffset == 0 ? null : PageFraction(),
                ShowBuilds: allPages.IsChecked == true
            );
            Host.Writes.Enqueue(db => db.SaveView(Id, view));
        }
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

    private void Zoom(float z)
    {
        z = Math.Clamp(z, 1, 4);
        var ratio = z / scroll.ZoomFactor;
        scroll.ChangeView(z == 1 ? 0 : scroll.HorizontalOffset * ratio,
            scroll.VerticalOffset * ratio, z, true);
    }

    private double PageTop(int number) => PageStart + pages.Take(number - 1)
        .Where(p => p.Frame.Visibility == Visibility.Visible).Sum(p => p.Frame.Height + roll.Spacing);

    private double PageFraction()
    {
        var fraction = (scroll.VerticalOffset / scroll.ZoomFactor - PageTop(current))
            / Math.Max(1, pages[current - 1].Frame.Height);
        // A short final slide cannot reach the top of the viewport. The space
        // above it belongs to the preceding slide and changes as builds reflow.
        // Let ScrollViewer clamp the destination again in the new layout.
        return !Book.IsNotebook && current == pages.Count && current > 1
            ? Math.Max(0, fraction) : fraction;
    }

    private void OpenReference(int page)
    {
        if (page < 1 || page > pages.Count)
        {
            Host.Report($"Reference slide {page} is unavailable.");
            return;
        }
        // Reveal an exact link locally without changing the shared preference.
        if (!Filter.Includes(page))
        {
            onlyMarked.IsChecked = false;
            ApplyBuilds(preservePosition: false);
        }
        Jump(page, animate: false);
    }

    // An explicit selection temporarily reveals only the requested build.
    // Arrow stepping still skips filtered slides.
    private void Jump(int page, bool animate = true)
    {
        if (page < 1 || page > pages.Count || !Filter.Includes(page)) return;
        // A pending filter pass can hide a jump target during an animated
        // scroll. Reveal it before scrolling and skip intermediate pages.
        if (BuildVisibility.Filters(page) || buildsPending)
        {
            if (pages.Any(p => p.HasPointer)) return;
            SetCurrent(page);
            ApplyBuilds(preservePosition: false);
            Go(page);
        }
        else Go(page, animate && !Filter.Enabled && !IsReference);
    }

    internal void Go(int page, bool animate = false)
    {
        if (page < 1 || page > pages.Count || pages[page - 1].Frame.Visibility == Visibility.Collapsed)
            return;
        dismissTools?.Invoke();
        if (page != current && BuildVisibility.Filters(current))
        {
            SetCurrent(page);
            ApplyBuilds(preservePosition: false);
            animate = false;
        }
        Root.UpdateLayout();
        selectedSlide = !Book.IsNotebook && !animate ? page : null;
        scroll.ChangeView(null, PageTop(page) * scroll.ZoomFactor, null, !animate);
        SetCurrent(page);
        updatePageLabel?.Invoke();
        Queue();
    }

    private void AnchorForPresentation()
    {
        if (!restored || (current == 1 && scroll.VerticalOffset == 0)) return;
        presentationAnchor = (current, scroll.VerticalOffset > 0 ? PageFraction() : 0);
        Queue();
    }

    internal void SetFullscreen(bool value)
    {
        if (fullscreen == value || readerHeading == null) return;
        fullscreen = value;
        dismissTools?.Invoke();
        placeDrawingTools?.Invoke(value);
        AnchorForPresentation();
        // The reference pane reflows too, but keeps its own page and toolbar.
        referenceEditor?.AnchorForPresentation();
        readerHeading.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
        if (toolbarSlot != null)
        {
            if (value) previousTools = toolbarSlot.Visibility;
            toolbarSlot.Visibility = value ? Visibility.Collapsed : previousTools;
        }
        Root.UpdateLayout();
        if (presentationAnchor is { } anchor && anchor.Page == current)
            scroll.ChangeView(null, Math.Max(0, (PageTop(current) + anchor.Fraction * pages[current - 1].Frame.Height) * scroll.ZoomFactor), null, true);
    }

    private Grid ReadingPane(ActionPanel bar, StackPanel back, out Action toggleTools)
    {
        var controls = Surface(Column(bar, BuildNavigator()), 4);
        controls.Style = UiStyle("ReaderToolsSurface");
        toolbarSlot = new Grid();
        toolbarSlot.Children.Add(controls);
        roll.Children.Insert(0, toolbarSlot);
        var reader = new Grid();
        reader.Children.Add(scroll);
        reader.Children.Add(emptySlides);
        var overlay = new ScrollViewer
        {
            VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed,
            HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        reader.Children.Add(overlay);
        var arrow = new FontIcon { FontSize = 14 };
        string Counter() => Empty ? "No slides" : $"{current} / {pages.Count}";
        var counter = Label(Counter(), 13);
        var chevron = Row(arrow, Label("Tools", 13), counter);
        updatePageLabel += () => counter.Text = Counter();
        void UpdateChevron()
        {
            bool visible = overlay.Content != null || (toolbarSlot.Visibility == Visibility.Visible
                && scroll.VerticalOffset < PageStart * scroll.ZoomFactor);
            arrow.Glyph = visible ? "\uE70E" : "\uE70D";
        }
        scroll.ViewChanged += (_, _) => UpdateChevron();
        void CloseOverlay()
        {
            if (overlay.Content == null) return;
            var offset = scroll.VerticalOffset;
            var previousStart = PageStart;
            overlay.Content = null;
            overlay.Visibility = Visibility.Collapsed;
            toolbarSlot.Children.Add(controls);
            toolbarSlot.Height = double.NaN;
            reader.UpdateLayout();
            UpdateChevron();
            if (offset > previousStart * scroll.ZoomFactor && PageStart != previousStart)
                scroll.ChangeView(null, offset + (PageStart - previousStart) * scroll.ZoomFactor, null, true);
        }
        dismissTools = CloseOverlay;
        toggleTools = () =>
        {
            if (overlay.Content != null) { CloseOverlay(); return; }
            if (!fullscreen && scroll.VerticalOffset < 1)
            {
                toolbarSlot.Visibility = toolbarSlot.Visibility == Visibility.Visible
                    ? Visibility.Collapsed : Visibility.Visible;
                UpdateChevron();
                Queue();
                return;
            }
            toolbarSlot.Height = toolbarSlot.ActualHeight;
            toolbarSlot.Children.Clear();
            overlay.Margin = new Thickness(0, fullscreen ? 52 : 0, 0, 0);
            overlay.Content = controls;
            overlay.Visibility = Visibility.Visible;
            UpdateChevron();
        };
        var toggle = Named(Btn("Slide tools and navigation", toggleTools), "Slide tools and navigation");
        toggle.Content = chevron;
        toolbarSlot.Loaded += (_, _) => UpdateChevron();
        toggle.Style = UiStyle("SubtleButtonStyle");
        back.Children.Add(toggle);
        return reader;
    }

    private FrameworkElement BuildNavigator()
    {
        onlyMarked.Content = "Annotated only";
        onlyMarked.VerticalAlignment = VerticalAlignment.Top;
        Named(onlyMarked, "Show only annotated slides");
        slideList = Named(new ListView
        {
            ItemsPanel = (ItemsPanelTemplate)Application.Current.Resources["SlideNumberPanel"],
            ItemContainerStyle = UiStyle("SlideNumberItem"),
            SingleSelectionFollowsFocus = false, IsItemClickEnabled = true,
        }, "Slides");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(slideList, "SlideNumbers");
        ScrollViewer.SetHorizontalScrollMode(slideList, ScrollMode.Disabled);
        ScrollViewer.SetHorizontalScrollBarVisibility(slideList, ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollMode(slideList, ScrollMode.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(slideList, ScrollBarVisibility.Disabled);
        slideList.ContainerContentChanging += (_, e) =>
        {
            if (e.InRecycleQueue) return;
            int number = listedSlides[e.ItemIndex];
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(e.ItemContainer,
                annotated.Contains(number) ? $"Slide {number}, annotated" : $"Slide {number}");
        };
        // The current page is still a useful target when it is partly offscreen.
        slideList.ItemClick += (_, e) =>
        {
            if (Equals(e.ClickedItem, slideList.SelectedItem) && !syncingNavigator)
                Jump(listedSlides[slideList.SelectedIndex]);
        };
        slideList.SelectionChanged += (_, _) =>
        {
            if (syncingNavigator || slideList.SelectedIndex < 0) return;
            Jump(listedSlides[slideList.SelectedIndex]);
        };
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(slideList, 1);
        grid.Children.Add(onlyMarked);
        grid.Children.Add(slideList);
        SyncNavigator(true);
        return grid;
    }

    private void SyncNavigator(bool rebuild = false)
    {
        if (slideList == null) return;
        syncingNavigator = true;
        try
        {
            if (rebuild)
            {
                listedSlides = pages.Where(p => p.Frame.Visibility == Visibility.Visible)
                    .Select(p => p.Number).ToArray();
                slideList.ItemsSource = listedSlides.Select(n => annotated.Contains(n) ? $"{n} ●" : n.ToString()).ToArray();
            }
            slideList.SelectedIndex = Math.Max(-1, Array.BinarySearch(listedSlides, current));
        }
        finally { syncingNavigator = false; }
    }

    private void SetCurrent(int page)
    {
        if (current == page) return;
        current = page;
        SyncNavigator();
        if (restored) followReference?.Invoke(page);
        pageChanged?.Invoke();
    }

    private async void History(bool redo)
    {
        TextPage?.FinishText(true);
        if (!await Host.Writes.Flush() || disposed || pages.Any(p => p.HasPointer)) return;
        if (Host.Db.History(Id, redo) is int page)
        {
            if (page < 1 || page > pages.Count)
            {
                UpdateHistory();
                Host.Report($"Slide {page} is unavailable. Export talk notes to recover its annotations.");
                return;
            }
            pages[page - 1].Reload();
            MarkChanged(page);
            Go(page);
        }
    }

    internal void MarkChanged(int page, bool? hasMarks = null)
    {
        bool changed = (hasMarks ?? Host.Db.HasMarks(Id, page)) ? annotated.Add(page) : annotated.Remove(page);
        if (changed)
        {
            if (Filter.Enabled || builds.Contains(page)) ApplyBuilds();
            else
            {
                Marked();
                SyncNavigator(true);
            }
        }
        if (hasMarks == null) UpdateHistory();
        else
        {
            undo.IsEnabled = true;
            SetUndoHint(false);
            redo.IsEnabled = false;
        }
        if (Book.IsNotebook && annotated.Contains(page) && page == pages.Count)
        {
            AddBlankPage();
            Save();
        }
    }

    private void ListPages() => pageList.ItemsSource = pages
        .Where(p => p.Frame.Visibility == Visibility.Visible && (onlyMarked.IsChecked != true || annotated.Contains(p.Number)))
        .Select(p => new PageChoice(p.Number, annotated.Contains(p.Number))).ToList();

    private int? StepTarget(int direction)
    {
        for (int n = current + direction; n >= 1 && n <= pages.Count; n += direction)
            if (pages[n - 1].Frame.Visibility == Visibility.Visible)
                return n;
        return null;
    }

    private void Step(int direction)
    {
        if (StepTarget(direction) is int next) Go(next);
    }

    private void Marked()
    {
        updatePageLabel?.Invoke();
        if (pageMenu.IsOpen) ListPages();
    }

    private void UpdateHistory()
    {
        undo.IsEnabled = Host.Db.HasHistory(Id, false);
        SetUndoHint(!undo.IsEnabled && Host.Db.UndoClearedBySync(Id));
        redo.IsEnabled = Host.Db.HasHistory(Id, true);
    }

    private void SetUndoHint(bool lost)
    {
        var hint = lost
            ? "Undo history was cleared when sync merged changes to protect edits from other devices."
            : "Undo (Ctrl+Z)";
        ToolTipService.SetToolTip(undoTarget, hint);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(undo, hint);
    }

    private Material? Preferred() => Host.DefaultDeck(Talk);

    internal SlideReference? DisplayedSlide =>
        referenceEditor is { Empty: false, restored: true, Root.Visibility: Visibility.Visible,
            Book: { Version: { } version } deck } editor
            ? new(deck.Deck, version, editor.current) : null;

    internal void FollowTag(NotebookAnchor anchor)
    {
        if (anchor.Slide is not int slide) return;
        if (referenceEditor is { } editor && (anchor.Source is not { } source
            || source.Deck == editor.Book.Deck && source.Version == editor.Book.Version))
        {
            editor.Root.Visibility = Visibility.Visible;
            editor.OpenReference(slide);
        }
        else Host.SwitchWorkspace(Talk, null, anchor);
    }

    // A wrapped toolbar can otherwise take the entire pane when the touch
    // keyboard opens. Keep it scrollable and leave at least half for paper.
    private static void ReservePaper(Grid pane, ScrollViewer commands) =>
        pane.SizeChanged += (_, e) => commands.MaxHeight = Math.Max(0, e.NewSize.Height / 2 - pane.RowSpacing);

    private async Task<FrameworkElement> ReferencePane(ActionPanel notebookTools)
    {
        var openReference = Btn("Open this page’s reference", () =>
        {
            Host.SwitchWorkspace(Talk, null);
        });
        openReference.Visibility = Visibility.Collapsed;
        var commands = Scroll(Surface(Column(notebookTools, openReference), 6));
        var notes = Sections(commands, scroll);
        ReservePaper(notes, commands);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(notes, "Talk notebook");
        NotebookAnchor? FirstTag(int page) => NotebookTag.Groups(
            Host.Db.NotebookMarks(Id, page)).FirstOrDefault()?.Anchor;
        var initial = RequestedTag ?? FirstTag(saved.Page);
        var exact = initial?.Source;
        var m = exact == null ? Preferred() : Talk.Materials.FirstOrDefault(m => m.Url == exact.Deck)
            ?? new Material("Reference slides", exact.Deck);
        if (m == null)
        {
            return notes;
        }
        notebookTools.Children.Insert(0, Label("Notebook", 16));
        var b = Book with { Deck = m.Url, Version = exact?.Version ?? Host.Db.CachedVersion(Book with { Deck = m.Url }) };
        var cached = Host.Db.CachePath(b);
        var opened = await Slides.TryOpenReference(cached);
        if (opened != null && b.Version == null)
        {
            var hash = await Library.PdfHash(cached, default);
            Host.Db.BindCachedBook(b, cached, hash, adoptLegacy: true);
            b = b with { Version = hash };
            cached = Host.Db.CachePath(b);
        }
        if (opened == null)
        {
            var repair = File.Exists(cached);
            var download = Tools(Label(repair ? "Reference PDF unreadable. Your notebook is available." : "Reference PDF unavailable."),
                Btn(repair ? "Download reference again" : exact == null ? "Load reference slides" : "Download original reference slides",
                    () => Host.LoadReference(this, m, b.Version, repair, initial)));
            followReference = page =>
            {
                var link = FirstTag(page)?.Source;
                var different = link != null && (link.Deck != b.Deck || link.Version != b.Version);
                openReference.Visibility = different ? Visibility.Visible : Visibility.Collapsed;
                download.Visibility = different ? Visibility.Collapsed : Visibility.Visible;
            };
            return Sections(download, notes);
        }
        var linked = initial?.Slide;
        var reference = linked ?? Host.Db.View(Host.Db.Open(b)).Page;
        referenceEditor = new Workspace(Host, b, Talk, m, cached, reference) { exactReferenceStart = linked.HasValue };
        await referenceEditor.Initialize(opened);
        referenceEditor.pageChanged = Runs.Break;
        followReference = page =>
        {
            var first = FirstTag(page);
            var link = first?.Source;
            var different = link != null && (link.Deck != b.Deck || link.Version != b.Version);
            openReference.Visibility = different ? Visibility.Visible : Visibility.Collapsed;
            referenceEditor.Root.Visibility = different ? Visibility.Collapsed : Visibility.Visible;
            if (!different && first?.Slide is int stored)
                referenceEditor.OpenReference(stored);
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
        const double gripSize = 32;
        double Limit(double desired)
        {
            var available = (stacked ? grid.ActualHeight : grid.ActualWidth) - gripSize;
            var minimum = Math.Clamp((stacked ? 200 : 300) / Math.Max(1, available), .2, .5);
            return Math.Clamp(desired, minimum, 1 - minimum);
        }
        void Place()
        {
            var effective = Limit(fraction);
            var first = new GridLength(effective, GridUnitType.Star);
            var second = new GridLength(1 - effective, GridUnitType.Star);
            grid.RowDefinitions.Clear();
            grid.ColumnDefinitions.Clear();
            Grid.SetRow(drag, stacked ? 1 : 0);
            Grid.SetRow(notes, stacked ? 2 : 0);
            Grid.SetColumn(drag, stacked ? 0 : 1);
            Grid.SetColumn(notes, stacked ? 0 : 2);
            foreach (var length in new[] { first, new GridLength(gripSize), second })
            {
                if (stacked)
                    grid.RowDefinitions.Add(new() { Height = length });
                else
                    grid.ColumnDefinitions.Add(new() { Width = length });
            }
        }
        void Adjust(double delta)
        {
            fraction = Limit(Limit(fraction) + delta);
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
        disposed = true;
        comparison.Cancel();
        comparison.Dispose();
        update.Stop();
        Host.PreferencesChanged -= syncPreferences;
        foreach (var p in pages)
            p.Release();
        referenceEditor?.Dispose();
        links?.Dispose();
        pdf = null;
    }
}
