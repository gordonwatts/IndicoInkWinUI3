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
    internal readonly Network Net = new(Credentials.Read);
    internal readonly Slides Decks;
    internal Preferences Prefs;
    private readonly NavigationView nav = new()
    {
        IsBackButtonVisible = NavigationViewBackButtonVisible.Collapsed,
        IsSettingsVisible = false,
        OpenPaneLength = 188,
        PaneDisplayMode = NavigationViewPaneDisplayMode.Auto,
        PaneTitle = "IndicoInk",
    };
    private readonly Grid root = new() { Padding = new Thickness(18, 10, 18, 10), RowSpacing = 8 };
    private readonly TextBlock title = new()
    {
        FontSize = 26,
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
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

    public MainWindow(string folder, string? url)
    {
        Db = new(folder);
        Prefs = Db.Setting<Preferences>("preferences") ?? new();
        Decks = new(Db, Net);
        Title = "IndicoInk";
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "indicoink.ico");
        if (File.Exists(icon))
            AppWindow.SetIcon(icon);
        for (var i = 0; i < 3; i++)
            root.RowDefinitions.Add(
                new() { Height = i == 1 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto }
            );
        root.Children.Add(title);
        Grid.SetRow(body, 1);
        root.Children.Add(body);
        var feedback = Tools(cancel, retry, status);
        Grid.SetRow(feedback, 2);
        root.Children.Add(feedback);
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
            nav.MenuItems.Add(item);
        }
        nav.Content = root;
        Content = nav;
        nav.ItemInvoked += (_, e) =>
        {
            if (!changing && e.InvokedItemContainer?.Tag is string name)
                Show(name);
        };
        root.Loaded += (_, _) =>
        {
            Show("Library");
            if (url != null)
                OpenAddress(url);
        };
        AddKey(VirtualKey.L, VirtualKeyModifiers.Menu, () => Show("Library"));
        AddKey(VirtualKey.A, VirtualKeyModifiers.Menu, () => Show("Agenda"));
        AddKey(VirtualKey.F, VirtualKeyModifiers.Control, () =>
        {
            if (conference != null) Show("Search");
        });
        AddKey(VirtualKey.F11, VirtualKeyModifiers.None, ToggleFullscreen);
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
        Closed += (_, _) =>
        {
            running?.Cancel();
            refreshing?.Cancel();
            viewer?.Dispose();
            if (last != null)
                Db.Setting("window", last);
        };
    }

    internal void ToggleFullscreen() => AppWindow.SetPresenter(
        AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen
            ? AppWindowPresenterKind.Default : AppWindowPresenterKind.FullScreen);

    private void AddKey(VirtualKey key, VirtualKeyModifiers mods, Action action)
    {
        var k = new KeyboardAccelerator { Key = key, Modifiers = mods };
        k.Invoked += (_, e) =>
        {
            action();
            e.Handled = true;
        };
        nav.KeyboardAccelerators.Add(k);
    }

    internal void Report(string message) => status.Text = message;

    internal event Action? PreferencesChanged;

    internal void SavePrefs()
    {
        Db.Setting("preferences", Prefs);
        PreferencesChanged?.Invoke();
    }

    internal static TextBlock Label(string s, double size = 14) =>
        new()
        {
            Text = s,
            FontSize = size,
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

    internal async Task<bool> Dialog(
        string heading,
        object content,
        string accept,
        string dismiss = "Cancel",
        TextBox? noteEditor = null
    )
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
                CloseButtonText = dismiss,
                DefaultButton = ContentDialogButton.Close,
            };
            bool submitted = false;
            if (noteEditor != null)
            {
                d.Opened += (_, _) =>
                {
                    noteEditor.Focus(FocusState.Programmatic);
                    noteEditor.SelectionStart = noteEditor.Text.Length;
                };
                noteEditor.PreviewKeyDown += (_, e) =>
                {
                    var shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift);
                    if (e.Key != VirtualKey.Enter || shift.HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)) return;
                    e.Handled = submitted = true;
                    d.Hide();
                };
            }
            return await d.ShowAsync() == ContentDialogResult.Primary || submitted;
        }
        finally
        {
            dialogs.Release();
        }
    }

    internal async void Run(Func<CancellationToken, Task> action)
    {
        if (running != null)
        {
            Report("Another operation is in progress.");
            return;
        }
        using var cts = new CancellationTokenSource();
        running = cts;
        retryAction = null;
        retry.Visibility = Visibility.Collapsed;
        cancel.Visibility = Visibility.Visible;
        try
        {
            await action(cts.Token);
        }
        catch (OperationCanceledException)
        {
            Report("Operation canceled.");
        }
        catch (Exception e)
        {
            Report(e.Message);
            retryAction = action;
            retry.Visibility = Visibility.Visible;
            if (Prefs.Logging)
                File.AppendAllText(
                    Path.Combine(Db.Folder, "indicoink.log"),
                    $"{DateTimeOffset.Now:u} {e.GetType().Name}\n"
                );
        }
        finally
        {
            running = null;
            cancel.Visibility = refreshing == null ? Visibility.Collapsed : Visibility.Visible;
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

    internal Task<string?> SavePath(string name, string extension, string? title = null)
    {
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
        {
            picker.InitialDirectory = folder;
            picker.FileName = Path.Combine(folder, picker.FileName);
        }
        if (picker.ShowDialog(new DialogOwner((nint)Hwnd)) != System.Windows.Forms.DialogResult.OK)
            return Task.FromResult<string?>(null);
        Db.Setting("saveDirectory", Path.GetDirectoryName(picker.FileName)!);
        return Task.FromResult<string?>(picker.FileName);
    }

    private void Show(string name)
    {
        if (conference == null && name is not ("Library" or "Settings"))
            name = "Library";
        viewer?.Dispose();
        viewer = null;
        navigationVersion++;
        nav.IsPaneVisible = true;
        nav.PaneDisplayMode = name == "Agenda" ? NavigationViewPaneDisplayMode.LeftCompact : NavigationViewPaneDisplayMode.Auto;
        section = name;
        title.Visibility = Visibility.Visible;
        title.Text = name;
        Report("");
        changing = true;
        foreach (var (label, item) in destinations)
            item.IsEnabled = conference != null || label is "Library" or "Settings";
        nav.SelectedItem = destinations.GetValueOrDefault(name);
        changing = false;
        if (nav.DisplayMode != NavigationViewDisplayMode.Expanded)
            nav.IsPaneOpen = false;
        body.Content = name switch
        {
            "Library" => LibraryPage(),
            "Settings" => SettingsPage(),
            _ => AgendaPage(name),
        };
    }

    private FrameworkElement LibraryPage()
    {
        var input = new TextBox
        {
            PlaceholderText = "Conference or agenda URL",
            MinWidth = 220,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var open = Btn("Open event", () => OpenAddress(input.Text));
        input.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter)
                OpenAddress(input.Text);
        };
        Named(input, "Conference or agenda URL");
        void Validate() => open.IsEnabled = Links.Web(input.Text.Trim()) != null;
        input.TextChanged += (_, _) => Validate();
        Validate();
        var address = new Grid { ColumnSpacing = 6 };
        address.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        address.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        address.Children.Add(input);
        Grid.SetColumn(open, 1);
        address.Children.Add(open);
        var intro = Column(address, Label("Recently opened", 18));
        var list = new ListView { SelectionMode = ListViewSelectionMode.None };
        foreach (var item in Db.Events())
        {
            var annotated = Db.Counts(item.Url).Values.Sum();
            var folder = Path.Combine(Db.Folder, "decks", Links.Hash(item.Url));
            var cached = Directory.Exists(folder)
                ? Directory.EnumerateFiles(folder, "*.pdf").Count()
                : 0;
            var heading = Btn(item.Title, () => OpenAddress(item.Url));
            heading.Content = Label(item.Title, 17);
            heading.Padding = new Thickness(0, 2, 4, 2);
            heading.BorderThickness = new Thickness(0);
            heading.Background = new SolidColorBrush(Colors.Transparent);
            var actions = More("Actions for " + item.Title,
                Command("Open event in browser", () => Run(_ => Launch(item.Url))),
                Command("Copy URL", () => Copy(item.Url)),
                Command("Delete event", () =>
                        Run(async ct =>
                        {
                            if (
                                !await Dialog(
                                    "Delete " + item.Title + "?",
                                    "This removes its local notes, bookmarks and cached slides.",
                                    "Delete"
                                )
                            )
                                return;
                            Db.Delete(item.Url);
                            if (conference?.Url == item.Url)
                            {
                                conference = null;
                                talk = null;
                            }
                            Show("Library");
                        })
                ));
            var stamp = DateTimeOffset.FromUnixTimeMilliseconds(item.Opened).ToLocalTime().ToString("g");
            var panel = Column(heading,
                Label(string.Join("  ·  ", new[] { item.Dates, new Uri(item.Url).Host, "Opened " + stamp }
                    .Where(v => v.Length > 0)), 13),
                Tools(Btn("Open agenda", () => OpenAddress(item.Url)), actions,
                    Label($"{annotated} annotated {(annotated == 1 ? "page" : "pages")}  ·  {cached} cached {(cached == 1 ? "deck" : "decks")}", 12)));
            panel.Spacing = 3;
            panel.Padding = new Thickness(4, 6, 4, 6);
            list.Items.Add(panel);
        }
        return Sections(intro, list.Items.Count == 0 ? Label("Open a conference above to see it here.") : list);
    }

    public void OpenAddress(string value) => Run(ct => LoadAddress(value, false, ct));

    private async void RefreshAgenda(string url)
    {
        if (refreshing != null)
            return;
        using var cts = new CancellationTokenSource();
        refreshing = cts;
        cancel.Visibility = Visibility.Visible;
        try
        {
            await LoadAddress(url, true, cts.Token);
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
            if (running == null)
                cancel.Visibility = Visibility.Collapsed;
        }
    }

    private async Task LoadAddress(string value, bool refresh, CancellationToken ct)
    {
        var url = Links.Web(value.Trim())
            ?? throw new InvalidDataException("Enter an HTTPS conference URL.");
        var eventUrl = Links.Event(url.AbsoluteUri);
        var saved = Db.Get(eventUrl?.AbsoluteUri ?? url.AbsoluteUri) ?? Db.Get(url.AbsoluteUri);
        var next = saved;
        if (saved == null || refresh)
        {
            Report("Fetching agenda from " + url.Host + "…");
            if (eventUrl != null && saved?.Web != true)
            {
                try
                {
                    next = await WithKey(() => Net.Event(eventUrl, ct));
                }
                catch (Exception e)
                    when (e is System.Text.Json.JsonException or InvalidDataException
                        || e
                            is HttpRequestException
                            {
                                StatusCode: System.Net.HttpStatusCode.NotFound
                                    or System.Net.HttpStatusCode.BadRequest
                                    or System.Net.HttpStatusCode.MethodNotAllowed
                            }
                    )
                {
                    next = await Extract(url, saved, ct);
                }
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
                            viewer?.Book != new Book(saved.Url, t.Id, mat.Url)
                            && old != null
                            && old.Mime != mat.Mime
                            && annotated.Any(b => b.Talk == t.Id && b.Deck == mat.Url)
                        )
                            await CheckVersion(new(saved.Url, t.Id, mat.Url), mat, ct);
                    }
                }
            }
            if (refresh && saved != null && Db.Get(saved.Url) == null)
                return;
            next = Db.Save(next!);
            if (refresh && (conference?.Url != next.Url || section != "Agenda" || viewer != null))
            {
                if (conference?.Url == next.Url)
                    conference = next;
                return;
            }
        }
        else
            Db.Touch(saved.Url);
        bool same = conference?.Url == next!.Url;
        conference = next;
        if (!same)
        {
            day = "";
            talk = null;
            query = "";
            agendaOffset = 0;
            agendaFilter = "All";
            revealTalk = null;
        }
        Show("Agenda");

    }

    private async Task<Conference> Extract(Uri url, Conference? old, CancellationToken ct)
    {
        var key = Credentials.Read(WebAgenda.Key(Prefs));
        if (key == null)
            throw new InvalidOperationException(
                "Configure the agenda extraction endpoint and its API key in Settings to import a webpage."
            );
        if (
            !await Dialog(
                "Import webpage agenda?",
                $"Send the public schedule at {url.Host} to {new Uri(Prefs.Endpoint).Host} for extraction?",
                "Import"
            )
        )
            throw new OperationCanceledException();
        return await WebAgenda.Import(url, Prefs, key, Net, old, ct);
    }

    private async Task<T> WithKey<T>(Func<Task<T>> action)
    {
        try
        {
            return await action();
        }
        catch (KeyRequiredException ex)
        {
            var box = new PasswordBox { Header = "API key for " + ex.Origin.Authority };
            if (
                !await Dialog("Private Indico resource", box, "Save key and retry")
                || string.IsNullOrWhiteSpace(box.Password)
            )
                throw new OperationCanceledException();
            Credentials.Save(ex.Origin.GetLeftPart(UriPartial.Authority), box.Password.Trim());
            box.Password = "";
            return await action();
        }
    }
}
