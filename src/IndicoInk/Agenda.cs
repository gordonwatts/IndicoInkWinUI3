using IndicoInk.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace IndicoInk;

public sealed partial class MainWindow
{
    private double agendaOffset;
    private bool localTime;
    private string agendaFilter = "All";

    private Talk DisplayTime(Talk source, string zoneId)
    {
        if (!localTime || !TimeZoneInfo.TryFindSystemTimeZoneById(zoneId, out var zone))
            return source;
        string Convert(string value)
        {
            if (
                !DateTime.TryParse(
                    value,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out var time
                ) || zone.IsInvalidTime(time)
            )
                return value;
            return TimeZoneInfo
                .ConvertTime(
                    DateTime.SpecifyKind(time, DateTimeKind.Unspecified),
                    zone,
                    TimeZoneInfo.Local
                )
                .ToString("yyyy-MM-dd HH:mm:ss");
        }
        return source with { Start = Convert(source.Start), End = Convert(source.End) };
    }

    private FrameworkElement AgendaPage(string name)
    {
        var ev = conference!;
        var bookmarks = Db.Bookmarks(ev.Url);
        var counts = Db.Counts(ev.Url);
        var displayTalks = ev.Talks.Select(t => DisplayTime(t, ev.Zone)).ToList();
        var days = displayTalks.Select(t => t.Day).Distinct().Order().ToList();
        if (!days.Contains(day))
            day = days.FirstOrDefault() ?? "";
        title.Text = name == "Agenda" ? ev.Title : name + " · " + ev.Title;
        var search = new TextBox
        {
            PlaceholderText = "Title, speaker, session, contribution ID or keyword",
            Text = query,
            MinWidth = 225,
        };
        var dates = new ComboBox
        {
            ItemsSource = days,
            SelectedItem = day,
            MinWidth = 135,
        };
        var results = new ContentControl
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
        };
        void Populate()
        {
            IEnumerable<Talk> matches = displayTalks;
            if (name == "Bookmarks")
                matches = matches.Where(t => bookmarks.Contains(t.Id));
            if (name == "Annotated")
                matches = matches.Where(t => counts.ContainsKey(t.Id));
            if (name == "Search")
                matches = matches.Where(t =>
                    string.Join(" ", t.Title, t.Speaker, t.Session, t.Id, t.Room, t.Keywords)
                        .Contains(query, StringComparison.CurrentCultureIgnoreCase)
                );
            if (name == "Agenda")
            {
                matches = matches.Where(t => t.Day == day);
                matches = agendaFilter switch
                {
                    "Bookmarked" => matches.Where(t => bookmarks.Contains(t.Id)),
                    "Annotated" => matches.Where(t => counts.ContainsKey(t.Id)),
                    "Slides available" => matches.Where(t => t.Materials.Any(m => m.IsSlide)),
                    _ => matches,
                };
            }
            var entries = matches.ToList();
            if (entries.Count == 0)
            {
                results.Content = Label("No matching talks.");
                return;
            }
            string Summary(Talk t) =>
                string.Join(
                    "  ·  ",
                    new[]
                    {
                        t.Time,
                        t.Speaker,
                        t.Room,
                        t.Materials.Any(m => m.IsSlide)
                            ? $"{t.Materials.Count(m => m.IsSlide)} slide deck(s)"
                            : "No slides",
                        counts.TryGetValue(t.Id, out var n) ? $"{n} annotated page(s)" : "",
                        bookmarks.Contains(t.Id) ? "★ Bookmarked" : "",
                        t.Archived ? "Removed upstream" : "",
                    }.Where(s => s.Length > 0)
                );
            FrameworkElement Card(Talk t)
            {
                var card = Btn(t.Title, () =>
                {
                    if (t.LinkedAgenda.Length > 0 || t.Id.StartsWith("session/"))
                    {
                        OpenLinkedAgenda(t);
                        return;
                    }
                    var material = DefaultDeck(t);
                    if (material == null && t.Materials.Count > 0)
                    {
                        Details(t);
                        return;
                    }
                    SwitchWorkspace(t, material);
                });
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(card, t.Title);
                var heading = Label(t.Title, 16);
                heading.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                card.Content = Column(heading, Label(Summary(t), 12));
                card.HorizontalContentAlignment = HorizontalAlignment.Left;
                card.HorizontalAlignment = HorizontalAlignment.Stretch;
                card.Padding = new Thickness(12, 8, 12, 8);
                var details = Btn("Details", () => Details(t));
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(
                    details,
                    "Details for " + t.Title
                );
                var g = new Grid { ColumnSpacing = 4 };
                g.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
                g.Children.Add(card);
                Grid.SetColumn(details, 1);
                g.Children.Add(details);
                return g;
            }
            if (name != "Agenda")
            {
                var list = new ListView
                {
                    ItemsSource = entries,
                    IsItemClickEnabled = true,
                    SelectionMode = ListViewSelectionMode.None,
                };
                list.ItemTemplate = (DataTemplate)
                    Microsoft.UI.Xaml.Markup.XamlReader.Load(
                        """
                        <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"><StackPanel Padding="6" Spacing="2"><TextBlock Text="{Binding Title}" FontWeight="SemiBold" TextWrapping="Wrap"/><StackPanel Orientation="Horizontal" Spacing="12"><TextBlock Text="{Binding Start}"/><TextBlock Text="{Binding Session}"/><TextBlock Text="{Binding Speaker}"/></StackPanel></StackPanel></DataTemplate>
                        """
                    );

                list.ItemClick += (_, e) => Details((Talk)e.ClickedItem);
                results.Content = list;
                return;
            }
            // Split the day into contiguous session blocks. Parallel blocks have a shared
            // time span and separate columns. A plenary occupies the full row.
            var groups =
                new List<(
                    string Session,
                    string Room,
                    string Start,
                    string End,
                    List<Talk> Talks
                )>();
            foreach (var track in entries.GroupBy(t => (t.Session, t.Room)))
            {
                List<Talk> block = [];
                string end = "";
                void Finish()
                {
                    if (block.Count > 0)
                        groups.Add((track.Key.Session, track.Key.Room, block[0].Start, end, block));
                    block = [];
                }
                foreach (var t in track.OrderBy(t => t.Start))
                {
                    if (
                        block.Count > 0
                        && DateTime.TryParse(t.Start, out var s)
                        && DateTime.TryParse(end, out var e)
                        && s > e.AddMinutes(15)
                    )
                        Finish();
                    if (block.Count == 0 || string.CompareOrdinal(t.End, end) > 0)
                        end = t.End.Length > 0 ? t.End : t.Start;
                    block.Add(t);
                }
                Finish();
            }
            var dayPanel = new StackPanel { Spacing = 18 };
            var sorted = groups.OrderBy(g => g.Start).ThenBy(g => g.Session).ToList();
            for (int i = 0; i < sorted.Count; )
            {
                int first = i;
                var until = sorted[i++].End;
                while (
                    i < sorted.Count
                    && sorted[i].Start.Length > 0
                    && string.CompareOrdinal(sorted[i].Start, until) < 0
                )
                {
                    if (string.CompareOrdinal(sorted[i].End, until) > 0)
                        until = sorted[i].End;
                    i++;
                }
                var parallel = sorted.GetRange(first, i - first);
                var row = new Grid { ColumnSpacing = 10, RowSpacing = 5 };
                row.RowDefinitions.Add(new() { Height = GridLength.Auto });
                var times = parallel
                    .SelectMany(g => g.Talks)
                    .Select(t => t.Start)
                    .Distinct()
                    .Order()
                    .ToList();
                foreach (var time in times)
                    row.RowDefinitions.Add(new() { Height = GridLength.Auto });
                for (int col = 0; col < parallel.Count; col++)
                {
                    var g = parallel[col];
                    row.ColumnDefinitions.Add(
                        new() { MinWidth = 280, Width = new GridLength(1, GridUnitType.Star) }
                    );
                    var heading = Label(g.Session, 19);
                    Grid.SetColumn(heading, col);
                    row.Children.Add(heading);
                    foreach (var slot in g.Talks.GroupBy(t => t.Start))
                    {
                        var cell = new StackPanel { Spacing = 4 };
                        foreach (var t in slot)
                            cell.Children.Add(Card(t));
                        Grid.SetColumn(cell, col);
                        Grid.SetRow(cell, 1 + times.IndexOf(slot.Key));
                        row.Children.Add(cell);
                    }
                }
                void Fit(double available) =>
                    row.Width = Math.Max(
                        parallel.Count * 300 + (parallel.Count - 1) * 10,
                        available - 20
                    );
                Fit(Math.Max(320, results.ActualWidth));
                SizeChangedEventHandler resized = (_, e) => Fit(e.NewSize.Width);
                row.Loaded += (_, _) =>
                {
                    Fit(results.ActualWidth);
                    results.SizeChanged += resized;
                };
                row.Unloaded += (_, _) => results.SizeChanged -= resized;
                dayPanel.Children.Add(row);
            }
            var scroller = Scroll(dayPanel);
            scroller.HorizontalScrollMode = ScrollMode.Enabled;
            scroller.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            var restore = agendaOffset;
            scroller.Loaded += (_, _) => scroller.ChangeView(null, restore, null, true);
            scroller.ViewChanged += (_, _) => agendaOffset = scroller.VerticalOffset;
            results.Content = scroller;
        }
        var top = Column();
        if (name == "Agenda")
        {
            var zone = new ComboBox
            {
                ItemsSource = new[] { "Event time", "Local time" },
                SelectedIndex = localTime ? 1 : 0,
            };
            zone.SelectionChanged += (_, _) =>
            {
                localTime = zone.SelectedIndex == 1;
                Show("Agenda");
            };
            var filter = new ComboBox
            {
                ItemsSource = new[] { "All", "Bookmarked", "Annotated", "Slides available" },
                SelectedItem = agendaFilter,
            };
            filter.SelectionChanged += (_, _) =>
            {
                agendaFilter = filter.SelectedItem as string ?? "All";
                Populate();
            };
            top.Children.Add(
                Tools(
                    Label(
                        ev.Dates
                            + "   ·   "
                            + (localTime ? TimeZoneInfo.Local.DisplayName : ev.Zone)
                    ),
                    zone,
                    filter
                )
            );
            dates.SelectionChanged += (_, _) =>
            {
                day = dates.SelectedItem as string ?? "";
                agendaOffset = 0;
                Populate();
            };
            top.Children.Add(
                Tools(
                    Btn("‹", () => dates.SelectedIndex = Math.Max(0, dates.SelectedIndex - 1)),
                    dates,
                    Btn("›", () =>
                        dates.SelectedIndex = Math.Min(days.Count - 1, dates.SelectedIndex + 1)
                    ),
                    Btn("Refresh", () => RefreshAgenda(ev.Url)),
                    Btn("Download talks", () => Run(Bulk)),
                    Btn("Export notes", () => Run(ct => Export(null, ct))),
                    Btn("Event URL", () => Run(_ => Launch(ev.Url))),
                    Btn("Copy URL", () => Copy(ev.Url))
                )
            );
        }
        else if (name == "Search")
        {
            search.TextChanged += (_, _) =>
            {
                query = search.Text;
                Populate();
            };
            top.Children.Add(search);
        }
        else
            top.Children.Add(Btn("Export event notes", () => Run(ct => Export(null, ct))));
        Populate();
        return Sections(top, results);
    }

    private void OpenLinkedAgenda(Talk t)
    {
        if (t.LinkedAgenda.Length > 0)
        {
            OpenAddress(t.LinkedAgenda);
            return;
        }
        var parent = Links.Event(conference!.Url);
        if (parent == null)
        {
            Details(t);
            return;
        }
        Run(async ct =>
        {
            var latest = await WithKey(() => Net.Event(parent, ct));
            var link = latest.Talks.FirstOrDefault(item => item.Id == t.Id)?.LinkedAgenda;
            if (string.IsNullOrWhiteSpace(link))
            {
                Details(t);
                Report("The session has no linked agenda URL.");
                return;
            }
            await LoadAddress(link, false, ct);
        });
    }

    internal Material? DefaultDeck(Talk t)
    {
        var decks = t
            .Materials.Where(m => m.IsSlide)
            .OrderBy(m => m.Archived)
            .ThenBy(m => m.IsPowerPoint)
            .ToList();
        var choice = Db.Selection(conference!.Url, t.Id);
        return decks.FirstOrDefault(m => m.Url == choice) ?? decks.FirstOrDefault();
    }

    private void Details(Talk t)
    {
        talk = t;
        title.Text = t.Title;
        var ev = conference!;
        var marked = Db.Bookmarks(ev.Url).Contains(t.Id);
        var panel = Column(
            Btn("‹ Back to " + section, () => Show(section)),
            Label(
                string.Join(
                    "   ·   ",
                    new[] { t.Start, t.Session, t.Room, t.Speaker }.Where(s => s.Length > 0)
                ),
                16
            ),
            Tools(Btn(marked ? "★ Remove bookmark" : "☆ Bookmark", () =>
                {
                    Db.Bookmark(ev.Url, t.Id, !marked);
                    Details(t);
                }), Btn("Open notebook", () => Run(ct => OpenWorkspace(t, null, ct))), Btn("Export talk", () => Run(ct => Export(t, ct))), Btn("Contribution URL", () => Run(_ => Launch(t.Url))), Btn("Copy URL", () => Copy(t.Url)))
        );
        if (t.LinkedAgenda.Length > 0 || t.Id.StartsWith("session/"))
            panel.Children.Add(Btn("Open linked agenda", () => OpenLinkedAgenda(t)));
        if (t.Archived)
            panel.Children.Add(
                Label(
                    "This talk was removed from the source agenda. Its local notes are available."
                )
            );
        panel.Children.Add(Label("Slide materials", 20));
        var selected = Db.Selection(ev.Url, t.Id);
        foreach (var m in t.Materials.OrderByDescending(m => m.Url == selected))
        {
            var b = new Book(ev.Url, t.Id, m.Url);
            var description =
                m.ToString()
                + (m.Url == selected ? "   ·   Selected" : "")
                + (File.Exists(Db.CachePath(b)) ? "   ·   Available offline" : "");
            panel.Children.Add(Label(description, 16));
            var actions = Row();
            if (m.IsSlide)
                actions.Children.Add(Btn("Open slides", () => Run(ct => OpenWorkspace(t, m, ct))));
            if (m.IsSlide && File.Exists(Db.CachePath(b)))
                actions.Children.Add(
                    Btn("Check for updated slides", () => Run(ct => CheckVersion(b, m, ct)))
                );
            actions.Children.Add(Btn("Open URL", () => Run(_ => Launch(m.Url))));
            actions.Children.Add(Btn("Copy URL", () => Copy(m.Url)));
            panel.Children.Add(actions);
        }
        if (!t.Materials.Any(m => m.IsSlide))
            panel.Children.Add(Label("No slide deck is attached. Use the notebook for this talk."));
        body.Content = Scroll(panel);
    }

    private async Task CheckVersion(Book book, Material m, CancellationToken ct)
    {
        var current = Db.CachePath(book);
        if (!File.Exists(current))
            return;
        var candidate = current + "." + Guid.NewGuid().ToString("N") + ".pdf";
        try
        {
            Report("Checking " + m.Title + "…");
            await WithKey(() => Decks.FetchTo(book, m, candidate, ct));
            static async Task<string> Hash(string path, CancellationToken token)
            {
                await using var data = File.OpenRead(path);
                return Convert
                    .ToHexString(
                        await System.Security.Cryptography.SHA256.HashDataAsync(data, token)
                    )
                    .ToLowerInvariant();
            }
            string digest = await Hash(candidate, ct);
            if (digest == await Hash(current, ct))
            {
                Report("The cached slides are current.");
                return;
            }
            var annotated = Db.Pages(Db.Open(book)).Count;
            if (
                annotated > 0
                && !await Dialog(
                    "Replace annotated slides?",
                    $"The downloaded deck has changed. Replacing it discards the ink and text on {annotated} annotated page(s) of this deck.",
                    "Replace and discard",
                    "Keep annotated copy"
                )
            )
            {
                Report("Kept the annotated copy.");
                return;
            }
            ct.ThrowIfCancellationRequested();
            Db.ReplaceCachedBook(book, candidate, digest);
            Report("Updated cached slides.");
        }
        finally
        {
            File.Delete(candidate);
        }
    }

    private async Task Bulk(CancellationToken ct)
    {
        var ev = conference!;
        var jobs = (
            from t in ev.Talks
            where !t.Archived
            from m in t.Materials
            where m.IsSlide && !m.Archived
            select (t, m)
        ).ToList();
        var failures = new List<string>();
        for (int i = 0; i < jobs.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var (t, m) = jobs[i];
            Report($"Downloading {i + 1} of {jobs.Count} · {m.Title}");
            try
            {
                await WithKey(() => Decks.Fetch(new(ev.Url, t.Id, m.Url), m, ct));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failures.Add(m.Title + " · " + ex.Message);
            }
        }
        if (failures.Count > 0)
            throw new IOException(
                $"{jobs.Count - failures.Count}/{jobs.Count} decks available offline. "
                    + failures[0]
            );
        Report($"{jobs.Count} slide decks available offline.");
    }

    private async Task OpenWorkspace(Talk t, Material? material, CancellationToken ct)
    {
        var ev = conference!;
        var b = new Book(ev.Url, t.Id, material?.Url ?? Book.Notebook);
        string? path = null;
        if (material != null)
        {
            Report("Preparing " + material.Title + "…");
            var progress = new Progress<long>(n =>
                Report($"Downloading {material.Title} · {n / 1048576.0:F1} MB")
            );
            long last = 0;
            path = await WithKey(() => Decks.Fetch(b, material, ct, (n, total) =>
                {
                    if (n - last > 524288 || n == total)
                    {
                        last = n;
                        ((IProgress<long>)progress).Report(n);
                    }
                }));
            Db.Select(b);
        }
        ct.ThrowIfCancellationRequested();
        viewer?.Dispose();
        var next = new Workspace(this, b, t, material, path);
        viewer = next;
        try
        {
            await next.Initialize();
        }
        catch
        {
            next.Dispose();
            viewer = null;
            throw;
        }
        talk = t;
        title.Visibility = Visibility.Collapsed;
        body.Content = next.Root;
        Report("");
    }

    internal void BackToAgenda()
    {
        Show("Agenda");
    }

    internal void SwitchWorkspace(Talk t, Material? m) => Run(ct => OpenWorkspace(t, m, ct));

    internal void ExportTalk(Talk t) => Run(ct => Export(t, ct));

    private FrameworkElement SettingsPage()
    {
        var p = Column(
            Label("Local data", 20),
            Label(Db.Folder),
            Btn("Open data folder", () =>
                Run(async _ =>
                {
                    await Launcher.LaunchFolderPathAsync(Db.Folder);
                })
            )
        );
        p.Children.Add(
            Btn("Import from Electron", () =>
                Run(async ct =>
                {
                    var picker = new Windows.Storage.Pickers.FileOpenPicker();
                    picker.FileTypeFilter.Add(".sqlite3");
                    picker.FileTypeFilter.Add(".db");
                    WinRT.Interop.InitializeWithWindow.Initialize(picker, (nint)Hwnd);
                    var file = await picker.PickSingleFileAsync();
                    if (file == null)
                        return;
                    Report("Importing conferences and cached decks…");
                    // Use a dedicated connection for background work while the UI remains responsive.
                    var result = await Task.Run(
                        () =>
                        {
                            using var copy = new Library(Db.Folder);
                            return copy.ImportElectron(file.Path, ct);
                        },
                        ct
                    );
                    Show("Library");
                    Report(
                        $"Imported {result.Events} conferences, {result.Marks} annotations and {result.Files} cached decks."
                    );
                })
            )
        );
        var logging = new ToggleSwitch
        {
            Header = "Record diagnostic errors",
            IsOn = Prefs.Logging,
        };
        logging.Toggled += (_, _) =>
        {
            Prefs = Prefs with { Logging = logging.IsOn };
            SavePrefs();
        };
        p.Children.Add(logging);
        p.Children.Add(Label("Pen palette", 20));
        var colors = new TextBox
        {
            Header = "Six hexadecimal colors, comma-separated",
            Text = string.Join(", ", Prefs.Colors),
            MaxWidth = 530,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        p.Children.Add(colors);
        p.Children.Add(
            Btn("Save palette", () =>
                Run(_ =>
                {
                    var v = colors.Text.Split(',', StringSplitOptions.TrimEntries);
                    if (
                        v.Length != 6
                        || v.Any(c =>
                            !System.Text.RegularExpressions.Regex.IsMatch(c, "^#[0-9a-fA-F]{6}$")
                        )
                    )
                        throw new ArgumentException("Enter six colors in #RRGGBB format.");
                    Prefs = Prefs with { Colors = v };
                    SavePrefs();
                    Report("Palette saved.");
                    return Task.CompletedTask;
                })
            )
        );
        p.Children.Add(Label("Indico API keys", 20));
        var origin = new TextBox
        {
            Header = "Indico site",
            PlaceholderText = "https://indico.cern.ch",
        };
        var secret = new PasswordBox { Header = "API key" };
        p.Children.Add(origin);
        p.Children.Add(secret);
        p.Children.Add(
            Btn("Save Indico key", () =>
                Run(_ =>
                {
                    var site = Links.Https(origin.Text)?.GetLeftPart(UriPartial.Authority)
                        ?? throw new ArgumentException("Enter an HTTPS site.");
                    if (string.IsNullOrWhiteSpace(secret.Password))
                        throw new ArgumentException("Enter an API key.");
                    Credentials.Save(site, secret.Password.Trim());
                    secret.Password = "";
                    Show("Settings");
                    Report("Key saved to Windows Credential Manager.");
                    return Task.CompletedTask;
                })
            )
        );
        foreach (var key in Credentials.Targets())
            p.Children.Add(
                Row(
                    Label(key),
                    Btn("Delete key", () =>
                        Run(async _ =>
                        {
                            if (await Dialog("Delete saved key?", key, "Delete"))
                            {
                                Credentials.Delete(key);
                                Show("Settings");
                            }
                        })
                    )
                )
            );
        p.Children.Add(Label("Webpage agenda extraction", 20));
        var endpoint = new TextBox { Header = "Responses API base URL", Text = Prefs.Endpoint };
        var model = new TextBox { Header = "Model", Text = Prefs.Model };
        var effort = new ComboBox
        {
            Header = "Reasoning effort",
            ItemsSource = new[] { "none", "low", "medium", "high", "xhigh", "max" },
            SelectedItem = Prefs.Effort,
        };
        var token = new PasswordBox { Header = "API key (leave blank to keep the saved key)" };
        foreach (var c in new Control[] { endpoint, model, effort, token })
            p.Children.Add(c);
        p.Children.Add(
            Btn("Save extraction settings", () =>
                Run(_ =>
                {
                    var url = Links.Web(endpoint.Text)
                        ?? throw new ArgumentException("Enter an HTTPS or loopback endpoint.");
                    if (string.IsNullOrWhiteSpace(model.Text))
                        throw new ArgumentException("Enter a model name.");
                    Prefs = Prefs with
                    {
                        Endpoint = url.AbsoluteUri.TrimEnd('/'),
                        Model = model.Text.Trim(),
                        Effort = (string)effort.SelectedItem,
                    };
                    if (!string.IsNullOrWhiteSpace(token.Password))
                        Credentials.Save(WebAgenda.Key(Prefs), token.Password.Trim());
                    SavePrefs();
                    Show("Settings");
                    Report("Extraction settings saved.");
                    return Task.CompletedTask;
                })
            )
        );
        p.MaxWidth = 720;
        p.HorizontalAlignment = HorizontalAlignment.Left;
        return Scroll(p);
    }
}
