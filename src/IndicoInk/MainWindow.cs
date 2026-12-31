using IndicoInk.Core;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.Storage.Pickers;
using Windows.System;
using WinRT.Interop;

namespace IndicoInk;

public sealed partial class MainWindow : Window
{
    internal readonly Library Db;
    internal readonly ReaderWrites Writes;
    private bool closingReader;
    internal readonly Network Net = new(Credentials.Read);
    internal readonly Slides Decks;
    internal Preferences Prefs;
    private readonly NavigationView nav = new()
    {
        KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden,
        IsBackButtonVisible = NavigationViewBackButtonVisible.Collapsed,
        IsSettingsVisible = false,
        OpenPaneLength = 188,
        PaneDisplayMode = NavigationViewPaneDisplayMode.Auto,
        PaneTitle = "IndicoInk",
    };
    private readonly Grid root = new() { Padding = new Thickness(18, 10, 18, 10), RowSpacing = 8 };
    private readonly TextBlock title = new()
    {
        Style = UiStyle("TitleTextBlockStyle"),
        TextWrapping = TextWrapping.Wrap,
    };
    private readonly ContentControl body = new()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        VerticalContentAlignment = VerticalAlignment.Stretch,
    };
    private readonly TextBlock status = new()
    {
        TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center,
        IsTextSelectionEnabled = true,
    };
    private readonly TextBlock activityText = Label("");
    private readonly ProgressBar downloadBar = new()
    {
        Width = 240, Maximum = 1, Visibility = Visibility.Collapsed,
    };
    private readonly ProgressRing activityRing = new() { Width = 24, Height = 24, IsActive = false };
    private readonly Grid shell = new() { KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden };
    private readonly Grid reader = new();
    private readonly Grid activity = new();
    private readonly Button activityCancel = new() { Content = "Cancel" };
    private readonly List<CancellationTokenSource> visibleOperations = [];
    private readonly ActionPanel feedback;
    private readonly Border leaveFullscreen;
    private readonly Button cancel = new()
    {
        Content = "Cancel",
        Visibility = Visibility.Collapsed,
    };
    private readonly Button retry = new() { Content = "Retry", Visibility = Visibility.Collapsed };
    private readonly Dictionary<string, NavigationViewItem> destinations = [];
    private CancellationTokenSource? running,
        refreshing;
    private readonly SemaphoreSlim dialogs = new(1);
    private Func<CancellationToken, Task>? retryAction;
    private string section = "Library",
        day = "",
        query = "";
    private Conference? conference;
    private Talk? talk;
    private Workspace? viewer;
    private bool changing;
    private int navigationVersion;
    internal long Hwnd => WindowNative.GetWindowHandle(this);

    private sealed record Placement(int X, int Y, int Width, int Height, bool Maximized);

    public MainWindow(Library library, string? url)
    {
        Db = library;
        Writes = new(library.Folder, ScheduleFolderSync, ex =>
            Report("Edits are still in memory. Go back to retry saving before closing. " + ex.Message));
        Prefs = Db.Setting<Preferences>("preferences") ?? new();
        Decks = new(Db, Net, VerifyPdf) { Report = Report, ConfirmPowerPoint = ConfirmConversion };
        Title = "IndicoInk";
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "indicoink.ico");
        if (File.Exists(icon))
            AppWindow.SetIcon(icon);
        for (var i = 0; i < 2; i++)
            root.RowDefinitions.Add(
                new() { Height = i == 1 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto }
            );
        root.Children.Add(title);
        Grid.SetRow(body, 1);
        root.Children.Add(body);
        AddReviewNotice();
        activity.Style = UiStyle("PageSurface");
        activity.TabFocusNavigation = KeyboardNavigationMode.Cycle;
        Named(downloadBar, "Slide download progress");
        var waitPanel = Column(activityRing, activityText, downloadBar, activityCancel);
        waitPanel.HorizontalAlignment = HorizontalAlignment.Center;
        waitPanel.VerticalAlignment = VerticalAlignment.Center;
        waitPanel.Margin = new Thickness(16);
        activityCancel.HorizontalAlignment = HorizontalAlignment.Center;
        activityText.TextAlignment = TextAlignment.Center;
        activityText.MaxLines = 3;
        activityText.TextTrimming = TextTrimming.CharacterEllipsis;
        status.TextTrimming = TextTrimming.CharacterEllipsis;
        Named(activityCancel, "Cancel operation");
        activityCancel.Click += (_, _) =>
        {
            visibleOperations.LastOrDefault()?.Cancel();
            activityCancel.IsEnabled = false;
        };
        activity.Children.Add(waitPanel);
        activity.Visibility = Visibility.Collapsed;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(activityText, "OperationActivity");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(activityText,
            Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        openExportFolder.Click += async (_, _) =>
        {
            if (openExportFolder.Tag is not string folder) return;
            try
            {
                if (!await Launcher.LaunchFolderPathAsync(folder))
                    Report("Could not open the export folder. " + folder);
            }
            catch (Exception ex)
            {
                Report("Could not open the export folder. " + ex.Message);
            }
        };
        status.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
        {
            openExportFolder.Visibility = Visibility.Collapsed;
            openExportFolder.Tag = null;
        });
        feedback = Tools(cancel, retry, openExportFolder, status);
        feedback.Margin = new Thickness(6, 2, 6, 2);
        feedback.Visibility = Visibility.Collapsed;
        shell.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        shell.RowDefinitions.Add(new() { Height = GridLength.Auto });
        shell.Children.Add(nav);
        reader.Visibility = Visibility.Collapsed;
        shell.Children.Add(reader);
        leaveFullscreen = FullscreenAction(IconButton(Symbol.BackToWindow, "Exit full screen", ToggleFullscreen));
        leaveFullscreen.Visibility = Visibility.Collapsed;
        // Navigation can replace the reader without changing the presenter.
        // Keep an exit available on every destination, including search.
        shell.Children.Add(leaveFullscreen);
        Grid.SetRow(feedback, 1);
        shell.Children.Add(feedback);
        Grid.SetRowSpan(activity, 2);
        shell.Children.Add(activity);
        cancel.Click += (_, _) =>
        {
            (running ?? refreshing)?.Cancel();
        };
        retry.Click += (_, _) =>
        {
            if (retryAction != null)
                Run(retryAction);
        };
        foreach (
            var (name, symbol) in new[]
            {
                ("Library", Symbol.Library),
                ("Agenda", Symbol.Calendar),
                ("Bookmarks", Symbol.Favorite),
                ("Annotated", Symbol.Edit),
                ("Search", Symbol.Find),
                ("Settings", Symbol.Setting),
            }
        )
        {
            var item = new NavigationViewItem
            {
                Content = name,
                Tag = name,
                Icon = new SymbolIcon(symbol),
            };
            destinations[name] = item;
            if (name == "Settings") nav.FooterMenuItems.Add(item);
            else nav.MenuItems.Add(item);
        }
        root.Style = UiStyle("PageSurface");
        // Minimal mode overlays the pane toggle on the content. Compact and
        // expanded modes already reserve space for it in the navigation rail.
        void PositionTitle() => title.Margin = nav.DisplayMode == NavigationViewDisplayMode.Minimal
            ? new Thickness(48, 0, 0, 0) : new Thickness(0);
        nav.DisplayModeChanged += (_, _) => PositionTitle();
        nav.Loaded += (_, _) => PositionTitle();
        nav.Content = root;
        Content = shell;
        nav.ItemInvoked += (_, e) =>
        {
            if (!changing && e.InvokedItemContainer?.Tag is string name)
                Show(name);
        };
        root.Loaded += (_, _) =>
        {
            Show("Library");
            StartFolderSync();
            if (url != null)
                OpenAddress(url);
        };
        AddKey(VirtualKey.L, VirtualKeyModifiers.Menu, () => Show("Library"));
        AddKey(VirtualKey.A, VirtualKeyModifiers.Menu, () => Show("Agenda"));
        AddKey(VirtualKey.F, VirtualKeyModifiers.Control, () =>
        {
            if (viewer is { } paper) Run(paper.Find, "Reading local text…");
            else if (conference != null) Show("Search");
        });
        AddKey(VirtualKey.F, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () =>
        {
            if (conference != null) Show("Search");
        });
        AddKey(VirtualKey.F11, VirtualKeyModifiers.None, ToggleFullscreen);
        shell.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Escape && AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen)
            {
                AppWindow.SetPresenter(AppWindowPresenterKind.Default);
                e.Handled = true;
            }
        };
        var pos = Db.Setting<Placement>("window");
        if (
            pos is { Width: >= 480, Height: >= 350 }
            && DisplayArea.GetFromPoint(new(pos.X + 40, pos.Y + 25), DisplayAreaFallback.None)
                != null
        )
        {
            AppWindow.MoveAndResize(new(pos.X, pos.Y, pos.Width, pos.Height));
            if (pos.Maximized && AppWindow.Presenter is OverlappedPresenter p)
                p.Maximize();
        }
        else
            AppWindow.Resize(new(1180, 820));
        var last = pos;
        AppWindow.Changed += (_, e) =>
        {
            if (e.DidPresenterChange) UpdateReaderPresentation();
            if (AppWindow.Presenter is not OverlappedPresenter p)
                return;
            if (p.State == OverlappedPresenterState.Restored)
                last = new(
                    AppWindow.Position.X,
                    AppWindow.Position.Y,
                    AppWindow.Size.Width,
                    AppWindow.Size.Height,
                    false
                );
            if (last != null && p.State == OverlappedPresenterState.Maximized)
                last = last with { Maximized = true };
        };
        AppWindow.Closing += async (_, args) =>
        {
            if (closingReader) { args.Cancel = true; return; }
            if (viewer == null && !Writes.Pending && syncDatabaseWork is not { IsCompleted: false })
                return;
            args.Cancel = true;
            closingReader = true;
            await Task.Yield();
            if (viewer != null) viewer.Root.IsHitTestVisible = false;
            viewer?.SavePosition();
            await WaitForSyncDatabase(default);
            if (!await Writes.Flush())
            {
                if (viewer != null) viewer.Root.IsHitTestVisible = true;
                closingReader = false;
                return;
            }
            StopFolderSync();
            closingReader = false;
            viewer?.Dispose();
            viewer = null;
            Close();
        };
        Closed += (_, _) =>
        {
            StopFolderSync();
            libraryLoad?.Cancel();
            running?.Cancel();
            refreshing?.Cancel();
            openingRefresh?.Cancel();
            viewer?.Dispose();
            if (preferencesPending)
                Db.Setting("preferences", Prefs);
            if (last != null)
                Db.Setting("window", last);
        };
    }

    internal void ToggleFullscreen() => AppWindow.SetPresenter(
        AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen
            ? AppWindowPresenterKind.Default : AppWindowPresenterKind.FullScreen);

    private void UpdateReaderPresentation()
    {
        bool full = AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen;
        viewer?.SetFullscreen(full && reader.Visibility == Visibility.Visible);
        leaveFullscreen.Visibility = full ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AddKey(VirtualKey key, VirtualKeyModifiers mods, Action action)
    {
        var k = new KeyboardAccelerator { Key = key, Modifiers = mods };
        k.Invoked += (_, e) =>
        {
            if (dialogs.CurrentCount != 0 && activity.Visibility != Visibility.Visible) action();
            e.Handled = true;
        };
        shell.KeyboardAccelerators.Add(k);
    }

    internal void Report(string message)
    {
        status.MaxLines = cancel.Visibility == Visibility.Visible ? 3 : 0;
        status.Text = message;
        feedback.Visibility = message.Length > 0 || retry.Visibility == Visibility.Visible
            || cancel.Visibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
        if (message.Length > 0 && activityRing.IsActive) activityText.Text = message;
    }

    private async Task IndicateWait(Func<Task> work, string description, CancellationTokenSource operation)
    {
        bool shown = false;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        void ShowActivity(object? sender, object e)
        {
            // A prompt can open before the first tick. Leave focus in the dialog
            // and keep the timer running in case a retry takes long enough to need it.
            if (dialogs.CurrentCount == 0) return;
            timer.Stop();
            shown = true;
            visibleOperations.Add(operation);
            activityCancel.IsEnabled = !operation.IsCancellationRequested;
            activityText.Text = string.IsNullOrEmpty(status.Text) ? description : status.Text;
            activityRing.IsActive = true;
            activity.Visibility = Visibility.Visible;
            reader.IsHitTestVisible = nav.IsHitTestVisible = false;
            activityCancel.Focus(FocusState.Programmatic);
        }
        timer.Tick += ShowActivity;
        timer.Start();
        try { await work(); }
        finally
        {
            timer.Stop();
            timer.Tick -= ShowActivity;
            if (shown) visibleOperations.Remove(operation);
            if (visibleOperations.Count == 0)
            {
                activity.Visibility = Visibility.Collapsed;
                activityRing.IsActive = false;
                reader.IsHitTestVisible = nav.IsHitTestVisible = true;
            }
            else activityCancel.IsEnabled = !visibleOperations[^1].IsCancellationRequested;
        }
    }

    internal event Action? PreferencesChanged;
    private bool preferencesPending;

    internal async void SavePrefs()
    {
        preferencesPending = true;
        PreferencesChanged?.Invoke();
        await WaitForSyncDatabase(default);
        if (!syncClosing && preferencesPending)
        {
            Db.Setting("preferences", Prefs);
            preferencesPending = false;
        }
    }

    internal static TextBlock Label(string s, double size = 14) =>
        new()
        {
            Text = s,
            Style = UiStyle(size switch
            {
                <= 13 => "CaptionTextBlockStyle", <= 15 => "BodyTextBlockStyle",
                <= 18 => "BodyStrongTextBlockStyle", _ => "SubtitleTextBlockStyle",
            }),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };

    internal static Button Btn(string s, Action action)
    {
        var b = new Button { Content = s, VerticalAlignment = VerticalAlignment.Center };
        b.Click += (_, _) => b.DispatcherQueue.TryEnqueue(() => action());
        return b;
    }

    internal static StackPanel Row(params FrameworkElement[] items)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var i in items)
            panel.Children.Add(i);
        return panel;
    }

    internal static StackPanel Column(params FrameworkElement[] items)
    {
        var panel = new StackPanel { Spacing = 10 };
        foreach (var i in items)
            panel.Children.Add(i);
        return panel;
    }

    internal static ScrollViewer Scroll(UIElement el) =>
        new() { Content = el, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

    internal static ActionPanel Tools(params FrameworkElement[] items)
    {
        var panel = new ActionPanel();
        foreach (var item in items)
            panel.Children.Add(item);
        return panel;
    }

    internal static Grid Sections(FrameworkElement top, FrameworkElement content)
    {
        var g = new Grid { RowSpacing = 8 };
        g.RowDefinitions.Add(new() { Height = GridLength.Auto });
        g.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        g.Children.Add(top);
        Grid.SetRow(content, 1);
        g.Children.Add(content);
        return g;
    }

    private async Task<PowerPointChoice> ConfirmConversion()
    {
        var remember = new CheckBox { Content = "Don’t show this again" };
        var content = Column(
            Label("IndicoInk will use Microsoft PowerPoint installed on this device to create a PDF for reading and annotation. Animations, transitions and embedded video may be lost."),
            remember);
        if (!await Dialog("Convert presentation to PDF?", content, "Convert"))
            return PowerPointChoice.Cancel;
        return remember.IsChecked == true ? PowerPointChoice.Always : PowerPointChoice.Convert;
    }

    internal async Task<bool> Dialog(
        string heading,
        object content,
        string accept,
        string dismiss = "Cancel"
    ) => await ShowChoice(heading, content, accept, dismiss) == ContentDialogResult.Primary;

    private async Task<ContentDialogResult> ShowChoice(
        string heading, object content, string accept, string dismiss, string alternative = "")
    {
        await dialogs.WaitAsync();
        try
        {
            var d = new ContentDialog
            {
                XamlRoot = root.XamlRoot,
                Title = heading,
                Content = content,
                PrimaryButtonText = accept,
                SecondaryButtonText = alternative,
                CloseButtonText = dismiss,
                DefaultButton = ContentDialogButton.Close,
            };
            return await d.ShowAsync();
        }
        finally
        {
            dialogs.Release();
        }
    }

    internal async void Run(Func<CancellationToken, Task> action, string description = "Working…")
    {
        if (running != null)
        {
            Report("Another operation is in progress.");
            return;
        }
        var version = navigationVersion;
        using var cts = new CancellationTokenSource();
        running = cts;
        retryAction = null;
        retry.Visibility = Visibility.Collapsed;
        cancel.Visibility = Visibility.Visible;
        try
        {
            Report(description);
            await IndicateWait(async () =>
            {
                await WaitForSyncDatabase(cts.Token);
                await action(cts.Token);
            }, description, cts);
            if (status.Text == description) Report("");
        }
        catch (OperationCanceledException)
        {
            Report("Operation canceled.");
        }
        catch (Exception e)
        {
            Report(e.Message);
            if (version == navigationVersion)
            {
                retryAction = action;
                retry.Visibility = Visibility.Visible;
            }
            DiagnosticLog.Record(Db.Folder, Prefs.Logging, e);
        }
        finally
        {
            running = null;
            ScheduleDeferredImport();
            cancel.Visibility = refreshing == null ? Visibility.Collapsed : Visibility.Visible;
            Report(status.Text);
        }
    }

    internal void Copy(string value) => Run(_ =>
    {
        // Use the desktop clipboard on the window's STA thread. The OLE copy
        // survives app exit and retries briefly if another application is reading.
        System.Windows.Forms.Clipboard.SetDataObject(value, true, 6, 60);
        Report("Link copied.");
        return Task.CompletedTask;
    });

    internal static async Task Launch(string value)
    {
        if (Links.BrowserAddress(value) is not Uri u || !await Launcher.LaunchUriAsync(u))
            throw new InvalidOperationException("Windows could not open this web link.");
    }

    private sealed class DialogOwner(nint handle) : System.Windows.Forms.IWin32Window
    {
        public nint Handle { get; } = handle;
    }

    internal async Task<string?> SavePath(string name, string extension, string? title = null)
    {
        // Let the originating flyout close before entering the native dialog's modal loop.
        await Task.Yield();
        using var picker = new System.Windows.Forms.SaveFileDialog
        {
            Title = title ?? "",
            FileName = string.Concat(
                    name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)
                )
                .TrimEnd('.'),
            DefaultExt = extension.TrimStart('.'),
            AddExtension = true,
            OverwritePrompt = true,
            RestoreDirectory = true,
            Filter = extension.TrimStart('.').ToUpperInvariant() + " files|*" + extension,
        };
        var folder = Db.Setting<string>("saveDirectory");
        if (folder != null && Directory.Exists(folder))
            picker.InitialDirectory = folder;
        if (picker.ShowDialog(new DialogOwner((nint)Hwnd)) != System.Windows.Forms.DialogResult.OK)
            return null;
        Db.Setting("saveDirectory", Path.GetDirectoryName(picker.FileName)!);
        return picker.FileName;
    }

    private async Task<bool> CanLeaveReader() =>
        !closingReader && (viewer is not { } previous || (await previous.FinishReading() && viewer == previous));

    private async void Show(string name)
    {
        if (await CanLeaveReader()) ShowPage(name);
    }

    private void ShowPage(string name)
    {
        if (conference == null && name is not ("Library" or "Settings"))
            name = "Library";
        viewer?.Dispose();
        viewer = null;
        ScheduleDeferredImport();
        libraryLoad?.Cancel();
        navigationVersion++;
        reader.Children.Clear();
        reader.Visibility = Visibility.Collapsed;
        nav.Visibility = Visibility.Visible;
        // Reader writes finish before navigation returns. Avoid counting on every pen stroke.
        if (syncConnection?.Paused == true)
            UpdateSyncIndicator();
        nav.IsPaneVisible = true;
        nav.PaneDisplayMode = name == "Agenda" ? NavigationViewPaneDisplayMode.LeftCompact : NavigationViewPaneDisplayMode.Auto;
        if (name != "Agenda") slideOrigins.Clear();
        section = name;
        retryAction = null;
        retry.Visibility = Visibility.Collapsed;
        title.Visibility = Visibility.Visible;
        title.Text = name;
        UpdateReviewNotice();
        Report("");
        changing = true;
        foreach (var (label, item) in destinations)
            item.IsEnabled = conference != null || label is "Library" or "Settings";
        nav.SelectedItem = destinations.GetValueOrDefault(name);
        changing = false;
        if (nav.DisplayMode != NavigationViewDisplayMode.Expanded)
            nav.IsPaneOpen = false;
        if (name != "Settings")
        {
            pausedQueue = null;
            syncCaption = null;
        }
        refreshSyncedPage = null;
        body.Content = name switch
        {
            "Library" => LibraryPage(),
            "Settings" => SettingsPage(),
            _ => AgendaPage(name),
        };
    }

    private static Grid SeparateScrollBar(ScrollViewer view, string name)
    {
        view.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
        var bar = new Microsoft.UI.Xaml.Controls.Primitives.ScrollBar
        {
            Orientation = Orientation.Vertical,
            IndicatorMode = Microsoft.UI.Xaml.Controls.Primitives.ScrollingIndicatorMode.MouseIndicator,
            Width = 24,
            SmallChange = 48,
            Visibility = Visibility.Collapsed,
        };
        Named(bar, name);
        var layout = new Grid { ColumnSpacing = 4 };
        layout.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        layout.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        layout.Children.Add(view);
        Grid.SetColumn(bar, 1);
        layout.Children.Add(bar);

        // ScrollViewer remains responsible for wheel, keyboard and touch panning.
        // Only user scroll events from the dedicated track drive ChangeView.
        void UpdateTrack()
        {
            bar.Maximum = view.ScrollableHeight;
            bar.ViewportSize = bar.LargeChange = view.ViewportHeight;
            bar.Value = view.VerticalOffset;
            bar.Visibility = bar.Maximum > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        view.LayoutUpdated += (_, _) => UpdateTrack();
        view.ViewChanged += (_, _) => bar.Value = view.VerticalOffset;
        bar.Scroll += (_, e) => view.ChangeView(null, e.NewValue, null, true);
        return layout;
    }

    private string addressDraft = "";

    private FrameworkElement LibraryPage()
    {
        var input = new TextBox
        {
            PlaceholderText = "Conference or agenda URL",
            Text = addressDraft,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var hint = Caption("Enter an HTTPS address or a local loopback URL without embedded credentials.");
        void Submit()
        {
            if (Links.Web(input.Text.Trim()) != null)
                OpenAddress(input.Text);
        }
        var open = Btn("Open event", Submit);
        input.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter) return;
            e.Handled = true;
            Submit();
        };
        Named(input, "Conference or agenda URL");
        void Validate()
        {
            addressDraft = input.Text;
            open.IsEnabled = Links.Web(addressDraft.Trim()) != null;
            hint.Visibility = open.IsEnabled || addressDraft.Length == 0
                ? Visibility.Collapsed : Visibility.Visible;
        }
        input.TextChanged += (_, _) => Validate();
        Validate();
        var address = new Grid { ColumnSpacing = 6, RowSpacing = 4 };
        address.RowDefinitions.Add(new() { Height = GridLength.Auto });
        address.RowDefinitions.Add(new() { Height = GridLength.Auto });
        address.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        address.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        address.Children.Add(input);
        Grid.SetColumn(open, 1);
        address.Children.Add(open);
        void ArrangeAddress()
        {
            bool wrap = address.ActualWidth < 220 + address.ColumnSpacing + open.ActualWidth;
            Grid.SetColumn(open, wrap ? 0 : 1);
            Grid.SetRow(open, wrap ? 1 : 0);
            open.HorizontalAlignment = HorizontalAlignment.Left;
        }
        address.SizeChanged += (_, _) => ArrangeAddress();
        open.SizeChanged += (_, _) => ArrangeAddress();
        var intro = Column(address, hint, Label("Recently opened", 18));
        libraryCards = new ItemsRepeater
        {
            ItemTemplate = new ConferenceCardFactory(BuildLibraryCard),
            Layout = new StackLayout { Spacing = 8 },
        };
        libraryMessage = Label("Loading conferences…");
        var cards = new Grid();
        libraryScroll = Scroll(libraryCards);
        cards.Children.Add(SeparateScrollBar(libraryScroll, "Scroll conferences"));
        cards.Children.Add(libraryMessage);
        RefreshLibraryCards();
        return Sections(intro, cards);
    }

    private void ForgetConference(string url)
    {
        foreach (var key in agendaOffsets.Keys.Where(k => k.Event == url).ToList())
            agendaOffsets.Remove(key);
        if (conference?.Url == url)
        {
            conference = null;
            talk = null;
        }
    }

    private FrameworkElement BuildLibraryCard(ConferenceSummary item)
    {
        var annotated = item.Annotated;
        var offline = item.Presentations == 0 ? "No presentations"
            : $"{item.Available} of {item.Presentations} {(item.Presentations == 1 ? "presentation" : "presentations")} available offline";
        var heading = Label(item.Title, 17);
        void Remove(bool everywhere) => Run(async ct =>
        {
            if (!await ConferenceRemoval.Request(Db, item, everywhere,
                    (title, message, accept) => Dialog(title, message, accept), ct))
                return;
            ForgetConference(item.Url);
            Show("Library");
        });
        var commands = new List<MenuFlyoutItemBase>
        {
            Command("Open event in browser", () => Run(_ => Launch(item.Url))),
            Command("Copy URL", () => Copy(item.Url)),
            Command(item.HideLocally ? "Hide on this device" : "Delete event", () => Remove(false)),
        };
        if (item.HideLocally)
            commands.Add(Command("Delete on all devices…", () => Remove(true)));
        var actions = More("Actions for " + item.Title, [.. commands]);
        var stamp = item.Opened is long opened
            ? "Opened " + DateTimeOffset.FromUnixTimeMilliseconds(opened).ToLocalTime().ToString("g")
            : "No local open recorded";
        var panel = Column(heading,
            Caption(string.Join("  ·  ", new[] { item.Dates, new Uri(item.Url).Host, stamp }
                .Where(v => v.Length > 0))),
            Caption($"{annotated} annotated {(annotated == 1 ? "page" : "pages")}  ·  {offline}"));
        panel.Spacing = 4;
        panel.Margin = new Thickness(0, 0, 44, 0);
        var opening = new ProgressBar { Visibility = Visibility.Collapsed };
        panel.Children.Add(opening);
        var tile = Named(Btn(item.Title, () => Run(async ct =>
        {
            opening.IsIndeterminate = true;
            opening.Visibility = Visibility.Visible;
            try
            {
                // Give the pressed card a frame before constructing a large cached timetable.
                await Task.Delay(20, ct);
                await LoadAddress(item.Url, false, ct);
            }
            finally
            {
                opening.Visibility = Visibility.Collapsed;
                opening.IsIndeterminate = false;
            }
        }, "Opening " + item.Title + "…")), "Open agenda for " + item.Title);
        tile.Style = UiStyle("SubtleButtonStyle");
        tile.Content = panel;
        tile.HorizontalAlignment = HorizontalAlignment.Stretch;
        tile.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        tile.Padding = new Thickness(12);
        var card = new Grid();
        card.Children.Add(tile);
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        actions.VerticalAlignment = VerticalAlignment.Center;
        actions.Margin = new Thickness(6);
        card.Children.Add(actions);
        return Surface(card, 0);
    }

    public void OpenAddress(string value) => Run(ct => LoadAddress(value, false, ct), "Opening conference…");

    private async void RefreshAgenda(string url)
    {
        if (refreshing != null)
            return;
        using var cts = new CancellationTokenSource();
        openingRefresh?.Cancel();
        refreshing = cts;
        cancel.Visibility = Visibility.Visible;
        try
        {
            await IndicateWait(async () =>
            {
                await WaitForSyncDatabase(cts.Token);
                await LoadAddress(url, true, cts.Token);
            }, "Refreshing agenda…", cts);
        }
        catch (OperationCanceledException)
        {
            Report("Agenda refresh canceled.");
        }
        catch (Exception e)
        {
            Report("Agenda refresh failed. " + e.Message);
        }
        finally
        {
            refreshing = null;
            ScheduleDeferredImport();
            if (running == null)
                cancel.Visibility = Visibility.Collapsed;
            Report(status.Text);
        }
    }

    private async Task LoadAddress(string value, bool refresh, CancellationToken ct, SlideOrigin? origin = null)
    {
        var url = Links.Web(value.Trim())
            ?? throw new InvalidDataException("Enter an HTTPS conference URL.");
        openingRefresh?.Cancel();
        var eventUrl = Links.Event(url.AbsoluteUri);
        var saved = await OnSyncDatabase(db =>
            AgendaSource.Saved(db, url, eventUrl), ct);
        var next = saved;
        if (saved == null || refresh)
        {
            Report("Fetching agenda from " + url.Host + "…");
            if (eventUrl != null && saved?.Web != true)
            {
                next = await IndicoImport.Load(
                    () => WithKey(() => Net.Event(eventUrl, ct)),
                    ChooseIndicoFallback,
                    () => Extract(url, saved, ct),
                    ct);
            }
            else
                next = await Extract(url, saved, ct);
            ct.ThrowIfCancellationRequested();
            if (refresh && saved != null)
            {
                var annotated = Db.Annotated(saved.Url);
                var prior = saved.Talks.ToDictionary(t => t.Id);
                foreach (var t in next!.Talks)
                {
                    if (!prior.TryGetValue(t.Id, out var oldTalk))
                        continue;
                    foreach (var mat in t.Materials.Where(m => m.IsSlide))
                    {
                        var old = oldTalk.Materials.FirstOrDefault(m => m.Url == mat.Url);
                        if (
                            !(viewer?.Book is { } active && (active with { Version = null }) == new Book(saved.Url, t.Id, mat.Url))
                            && old != null
                            && old.Mime != mat.Mime
                            && annotated.Any(b => b.Book.Talk == t.Id && b.Book.Deck == mat.Url)
                        )
                        {
                            var book = new Book(saved.Url, t.Id, mat.Url);
                            await WithSlideRecovery(t, mat, book, ct, () => CheckVersion(book, mat, ct));
                        }
                    }
                }
            }
            var removed = new List<string>();
            var copies = new List<SplitCopies>();
            next = await OnSyncDatabase(db =>
                refresh && saved != null && db.Get(saved.Url) == null
                    ? null : db.SaveFetched(next!, refresh, DateTimeOffset.UtcNow, removed, copies), ct);
            if (next == null)
                return;
            ScheduleFolderSync();
            await ShowAgendaRemovals(next, removed);
            if (await ReviewSplitCopies(next, copies)) return;
            if (refresh && (conference?.Url != next.Url || section != "Agenda" || viewer != null))
            {
                if (conference?.Url == next.Url)
                    conference = next;
                return;
            }
        }
        // Leave both the conference and link history untouched if saving fails.
        if (!await CanLeaveReader()) return;
        ct.ThrowIfCancellationRequested();
        if (!refresh)
        {
            Db.Touch(next!.Url);
            if (origin != null) slideOrigins.Push(origin);
            else slideOrigins.Clear();
        }
        bool same = conference?.Url == next!.Url;
        conference = next;
        if (!same)
        {
            day = "";
            talk = null;
            query = "";
            agendaFilter = "All";
            revealTalk = null;
        }
        var target = refresh ? new IndicoDestination() : IndicoDestination.Resolve(next, url);
        if (target.Talk is { } match)
        {
            day = DisplayTime(match, next.Zone).Day;
            revealTalk = match.Id;
            agendaFilter = "All";
        }
        ShowPage("Agenda");
        if (target.Notice != null) Report(target.Notice);
        if (target is { Talk: { } owner, Deck: { } deck })
            await OpenWorkspace(owner, deck, ct);
        if (!refresh && saved != null && refreshing == null)
            RefreshOnOpen(saved);
    }

    private async Task<IndicoFailureChoice> ChooseIndicoFallback(string reason)
    {
        var content = Column(
            Label("The conference server didn’t return a usable agenda."),
            Label("Reason — " + reason),
            Label("Retry, cancel to check the address, or use AI to extract the agenda from the conference webpage."));
        var result = await ShowChoice("Couldn’t read this Indico agenda", content, "Retry", "Cancel", "Try using AI…");
        return result switch
        {
            ContentDialogResult.Primary => IndicoFailureChoice.Retry,
            ContentDialogResult.Secondary => IndicoFailureChoice.TryAI,
            _ => IndicoFailureChoice.Cancel,
        };
    }

    private async Task<Conference> Extract(Uri url, Conference? old, CancellationToken ct)
    {
        var prefs = Prefs;
        var key = Credentials.Read(WebAgenda.Key(prefs));
        return await WebAgenda.ConfirmImport(url, prefs, key, Net, old, async message =>
        {
            var remember = new CheckBox { Content = "Never ask again for this AI service", IsChecked = false };
            var content = Scroll(Column(Label(message), remember,
                Label("This applies to all sites, including refreshes. You can restore prompts in Settings.", 13)));
            if (!await Dialog(old == null ? "Extract agenda using AI?" : "Refresh agenda using AI?",
                content, "Send to AI"))
                return AgendaConsent.Cancel;
            return remember.IsChecked == true ? AgendaConsent.Always : AgendaConsent.Send;
        }, service =>
        {
            Prefs = Prefs with { TrustedAgendaServices = [.. Prefs.TrustedAgendaServices.Append(service).Distinct()] };
            SavePrefs();
        }, ct, setup: new AgendaSetup(
            explanation => Dialog("Use AI to read this agenda?", Scroll(Column(
                Label("AI can turn the schedule on this webpage into an agenda. This requires an AI provider’s API key, not an Indico token."),
                Label(explanation),
                Caption("You’ll review the request before anything is sent."))), "Set up AI…"),
            () => ConfigureAgendaAI(ct)));
    }

    internal Task<T> WithKey<T>(Func<Task<T>> action) =>
        Net.WithToken(action, RequestToken, Credentials.Save);

    private async Task<(string Token, bool Remember)?> RequestToken(KeyRequiredException denied, bool hadToken)
    {
        var origin = denied.Origin.GetLeftPart(UriPartial.Authority);
        var box = new PasswordBox { Header = "Indico access token" };
        var remember = new CheckBox { Content = "Remember this token on this device", IsChecked = true };
        var resource = denied.Resource.StartsWith("/export/event/", StringComparison.Ordinal)
            ? "agenda for event " + Path.GetFileNameWithoutExtension(denied.Resource)
            : "attachment " + denied.Resource;
        var content = Column(
            Label(hadToken
                ? $"Your saved token didn’t grant access to the {resource} on {origin}. It may have expired or lack permission."
                : $"The {resource} on {origin} requires access. IndicoInk will send the token to this site to retry."),
            Label("Sign in to this Indico site and open API tokens in your account settings. Create a personal token with Classic API read access for agendas. If unavailable, contact the site administrator."),
            box, remember,
            Caption($"After a successful retry, Windows Credential Manager can store this token for agendas and downloads only on {origin} (same scheme, host and port). Remove it in Settings under Indico API keys."),
            Caption("Uncheck to use it once without changing any saved token."));
        try
        {
            if (!await Dialog("Indico access required", Scroll(content), "Retry with token") ||
                string.IsNullOrWhiteSpace(box.Password))
                return null;
            return (box.Password.Trim(), remember.IsChecked == true);
        }
        finally { box.Password = ""; }
    }
}
