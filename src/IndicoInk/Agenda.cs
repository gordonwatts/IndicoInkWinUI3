using IndicoInk.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace IndicoInk;

public sealed partial class MainWindow
{
    private readonly Dictionary<(string Event, string Day), double> agendaOffsets = [];
    private readonly Dictionary<(string Event, string Section), (string Id, double Offset, double Top)> listPositions = [];
    private string? revealTalk;
    private (string Event, string Id)? selectedAgendaTalk;
    private string agendaFilter = "All";

    private Talk DisplayTime(Talk source, string zoneId) =>
        new AgendaClock(zoneId, Prefs.LocalAgendaTime).Display(source);

    private FrameworkElement AgendaPage(string name)
    {
        var ev = conference!;
        var bookmarks = Db.Bookmarks(ev.Url);
        var counts = Db.Counts(ev.Url);
        var clock = new AgendaClock(ev.Zone, Prefs.LocalAgendaTime);
        var zoneLabel = Caption(clock.Label);
        var unavailable = new HashSet<string>();
        Talk Project(Talk original)
        {
            var result = clock.Display(original, out var failed);
            if (failed) unavailable.Add(original.Id);
            return result;
        }
        var displayTalks = ev.Talks.Select(Project).ToList();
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
        Named(search, "Search talks");
        var dates = new ComboBox
        {
            SelectedIndex = -1,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemTemplate = (DataTemplate)Application.Current.Resources["ConferenceDayTemplate"],
        };
        var annotatedDays = displayTalks.Where(t => counts.ContainsKey(t.Id)).Select(t => t.Day).ToHashSet();
        foreach (var date in days)
        {
            var label = DateOnly.TryParseExact(date, "yyyy-MM-dd", out var parsed)
                ? parsed.ToString("dddd, MMM d, yyyy") : date;
            if (annotatedDays.Contains(date))
                label += " · Annotated";
            dates.Items.Add(label);
        }
        dates.SelectedIndex = days.IndexOf(day);
        var resultCount = Label("", 13);
        var results = new ContentControl
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
        };
        var listKey = (ev.Url, name);
        void Populate(double? restoreList = null)
        {
            var entries = AgendaQuery.Select(displayTalks, name, day, agendaFilter, query, bookmarks, counts.Keys);
            resultCount.Text = $"{entries.Count} {(entries.Count == 1 ? "talk" : "talks")}";
            if (entries.Count == 0)
            {
                results.Content = Label(name switch
                {
                    "Bookmarks" => "Use the star beside a talk to bookmark it.",
                    "Annotated" => "Talks appear here when you write on a slide or notebook page.",
                    "Search" => "No talks match your search.",
                    "Agenda" when agendaFilter == "Annotated" && annotatedDays.Count > 0 =>
                        "No annotations on this day. Choose a day marked Annotated or open Annotated to see all days.",
                    "Agenda" when agendaFilter == "Annotated" => "No talks have annotations yet.",
                    _ => "No talks match this day and filter."
                });
                return;
            }
            Button? reveal = null;
            void ToggleBookmark(Talk t) => Run(_ =>
            {
                bool add = !bookmarks.Contains(t.Id);
                Db.Bookmark(ev.Url, t.Id, add);
                if (add) bookmarks.Add(t.Id); else bookmarks.Remove(t.Id);
                Populate();
                return Task.CompletedTask;
            });
            void Reveal(Talk t)
            {
                day = t.Day;
                selectedAgendaTalk = (ev.Url, t.Id);
                revealTalk = t.Id;
                agendaFilter = "All";
                Show("Agenda");
            }
            FrameworkElement Card(Talk t)
            {
                bool linked = t.LinkedAgenda.Length > 0 || t.Id.StartsWith("session/");
                var slideCount = t.Materials.Count(m => m.IsSlide);
                Border? source = null;
                void Remember()
                {
                    if (name == "Agenda" || source?.IsLoaded != true || results.Content is not ScrollViewer view)
                        return;
                    var top = source.TransformToVisual(view).TransformPoint(default).Y;
                    listPositions[listKey] = (t.Id, view.VerticalOffset, top);
                }
                var card = Btn(t.Title, () =>
                {
                    Remember();
                    if (name is "Bookmarks" or "Annotated") { Reveal(t); return; }
                    if (linked) { OpenLinkedAgenda(t); return; }
                    var material = DefaultDeck(t);
                    if (material == null && t.Materials.Count > 0) Details(t);
                    else SwitchWorkspace(t, material);
                });
                var time = t.Time;
                if (time.Length > 0 && t.End.Length >= 16 && t.End[11..16] != time)
                    time += "–" + t.End[11..16];
                var when = name == "Agenda" ? time : t.Day + "  " + time;
                var lines = Column();
                lines.Spacing = 2;
                if (when.Trim().Length > 0) lines.Children.Add(Label(when, 16));
                if (unavailable.Contains(t.Id)) lines.Children.Add(Caption(clock.FallbackLabel));
                var heading = Label(t.Title, 15);
                heading.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                lines.Children.Add(heading);
                var facts = new List<string>();
                facts.AddRange(new[] { t.Speaker, t.Room, name == "Agenda" ? "" : t.Session }.Where(x => x.Length > 0));
                if (linked) facts.Add("Linked agenda");
                else if (slideCount == 1) facts.Add("Slides");
                else if (slideCount > 1 && name != "Agenda") facts.Add($"{slideCount} decks");
                else if (slideCount == 0 && t.Materials.Count > 0) facts.Add("Materials");
                if (counts.TryGetValue(t.Id, out var notes))
                    facts.Add(notes == 1 ? "1 annotated page" : $"{notes} annotated pages");
                if (t.Archived) facts.Add("Removed from source agenda");
                if (facts.Count > 0) lines.Children.Add(Caption(string.Join("  ·  ", facts)));
                if (name is "Bookmarks" or "Annotated")
                    lines.Children.Add(Caption("Show on agenda"));
                card.Content = lines;
                card.Style = UiStyle("SubtleButtonStyle");
                card.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                card.HorizontalAlignment = HorizontalAlignment.Stretch;
                card.Padding = new Thickness(8, 4, 4, 4);
                Named(card, t.Archived ? t.Title + ", removed from source agenda" : t.Title);
                var primary = name is "Bookmarks" or "Annotated" ? "Show on agenda" : linked ? "Open linked agenda"
                    : slideCount > 0 ? "Open slides" : t.Materials.Count > 0 ? "Open materials" : "Open notebook";
                if (name is "Agenda" or "Search")
                {
                    var target = linked ? LinkedAgendaRoute.DefaultTarget(t.LinkedAgenda) : AgendaTarget.Automatic;
                    if (target == AgendaTarget.IndicoInk) primary = "Open in IndicoInk";
                    if (target == AgendaTarget.Browser)
                    {
                        primary = "Open in browser";
                        lines.Children.Add(Row(new FontIcon { Glyph = "\uE8A7", FontSize = 14 }, Caption(primary)));
                    }
                    else
                        lines.Children.Add(Caption(primary));
                }
                ToolTipService.SetToolTip(card, primary);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(card, primary);
                if (name == "Agenda" && t.Id == revealTalk) reveal = card;

                var actions = Row();
                actions.Spacing = 8;
                var star = IconButton(bookmarks.Contains(t.Id) ? Symbol.SolidStar : Symbol.OutlineStar,
                    (bookmarks.Contains(t.Id) ? "Remove bookmark for " : "Bookmark ") + t.Title,
                    () => { Remember(); ToggleBookmark(t); });
                star.Style = (Style)Application.Current.Resources["SubtleButtonStyle"];
                actions.Children.Add(star);
                if (name == "Agenda" && !linked && t.Materials.Count > 0)
                {
                    var notebook = IconButton(Symbol.Edit, "Open notebook for " + t.Title, () => SwitchWorkspace(t, null));
                    notebook.Style = star.Style;
                    actions.Children.Add(notebook);
                }
                var choices = new List<MenuFlyoutItemBase>();
                if (linked)
                    choices.Add(Command("Open in IndicoInk", () => OpenLinkedAgenda(t, AgendaTarget.IndicoInk)));
                else
                    choices.Add(Command("Open notebook", () => { Remember(); SwitchWorkspace(t, null); }));
                choices.Add(Command("Materials and details", () => { Remember(); Details(t); }));
                if (name != "Agenda")
                    choices.Add(Command("Show on agenda", () => { Remember(); Reveal(t); }));
                var url = linked && t.LinkedAgenda.Length > 0 ? t.LinkedAgenda : t.Url;
                var browser = Command("Open in browser", () =>
                {
                    if (linked) OpenLinkedAgenda(t, AgendaTarget.Browser);
                    else Run(_ => Launch(url));
                });
                browser.Icon = new FontIcon { Glyph = "\uE8A7" };
                choices.Add(browser);
                choices.Add(Command("Copy URL", () => Copy(url)));
                var more = More("Actions for " + t.Title, choices.ToArray());
                more.Style = (Style)Application.Current.Resources["SubtleButtonStyle"];
                actions.Children.Add(more);
                foreach (Button action in actions.Children)
                    action.MinWidth = action.MinHeight = 44;
                var g = new Grid { ColumnSpacing = 4, RowSpacing = 4 };
                g.RowDefinitions.Add(new() { Height = GridLength.Auto });
                g.RowDefinitions.Add(new() { Height = GridLength.Auto });
                g.RowDefinitions.Add(new() { Height = GridLength.Auto });
                g.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
                if (name == "Agenda")
                    g.GotFocus += (_, _) => selectedAgendaTalk = (ev.Url, t.Id);
                g.Children.Add(card);
                Grid.SetColumn(actions, 1);
                g.Children.Add(actions);
                // Keep the title readable even in a narrow parallel session column.
                g.SizeChanged += (_, e) =>
                {
                    bool stacked = e.NewSize.Width < 180 + actions.ActualWidth;
                    Grid.SetColumnSpan(card, stacked ? 2 : 1);
                    Grid.SetColumn(actions, stacked ? 0 : 1);
                    Grid.SetRow(actions, stacked ? 1 : 0);
                    actions.HorizontalAlignment = HorizontalAlignment.Left;
                };
                if (name == "Agenda" && !linked && slideCount > 1)
                {
                    var picker = DeckPicker(t, null, $"{slideCount} slide decks");
                    Grid.SetRow(picker, 2);
                    Grid.SetColumnSpan(picker, 2);
                    g.Children.Add(picker);
                }
                return source = Surface(g, 4);
            }
            if (name != "Agenda")
            {
                var list = new ItemsRepeater
                {
                    ItemsSource = entries,
                    Layout = new StackLayout { Spacing = 4 },
                    ItemTemplate = (DataTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load(
                        """<DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"><ContentControl HorizontalContentAlignment="Stretch" IsTabStop="False"/></DataTemplate>""")
                };
                list.ElementPrepared += (_, e) => ((ContentControl)e.Element).Content = Card(entries[e.Index]);
                var saved = listPositions.GetValueOrDefault(listKey);
                var view = RestoredList(list, restoreList ?? saved.Offset);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(view, "TalkList");
                // Sync refreshes pass the live scroll offset. On return from an action,
                // anchor the same card even when new annotations change row heights.
                if (restoreList == null && listPositions.Remove(listKey))
                {
                    var index = entries.FindIndex(t => t.Id == saved.Id);
                    if (index >= 0)
                        view.Loaded += (_, _) => view.DispatcherQueue.TryEnqueue(() =>
                        {
                            if (!view.IsLoaded || !ReferenceEquals(results.Content, view)) return;
                            var item = list.GetOrCreateElement(index);
                            view.UpdateLayout();
                            if (item is not ContentControl { Content: Border surface } || !surface.IsLoaded)
                                return;
                            // ChangeView can update VerticalOffset before the viewport transform
                            // catches up. Measure in content coordinates to avoid applying it twice.
                            var top = surface.TransformToVisual(list).TransformPoint(default).Y;
                            view.ChangeView(null, Math.Max(0, top - saved.Top), null, true);
                        });
                }
                results.Content = view;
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
                var row = new Grid { ColumnSpacing = 8, RowSpacing = 4 };
                var times = parallel.SelectMany(g => g.Talks).Select(t => t.Start).Distinct().Order().ToList();
                var clockLabels = times.Select((start, index) =>
                {
                    var clock = Label(start.Length >= 16 ? start[11..16] : "", 16);
                    clock.VerticalAlignment = VerticalAlignment.Top;
                    clock.Margin = new Thickness(0, 8, 4, 0);
                    Grid.SetRow(clock, index + 1);
                    row.Children.Add(clock);
                    return clock;
                }).ToList();
                var headings = new List<TextBlock>();
                var cells = new List<(int Track, int Time, StackPanel Panel, TextBlock Context)>();
                foreach (var (group, track) in parallel.Select((g, n) => (g, n)))
                {
                    var label = string.Join("  ·  ", new[] { group.Session, group.Room }.Where(v => v.Length > 0));
                    var heading = Label(label, 16);
                    heading.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                    heading.Foreground = (Brush)Application.Current.Resources["AccentTextFillColorPrimaryBrush"];
                    headings.Add(heading);
                    row.Children.Add(heading);
                    foreach (var slot in group.Talks.GroupBy(t => t.Start))
                    {
                        var context = Label(label, 13);
                        context.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                        context.Foreground = heading.Foreground;
                        var cell = Column(context);
                        cell.Spacing = 3;
                        foreach (var t in slot) cell.Children.Add(Card(t));
                        cells.Add((track, times.IndexOf(slot.Key), cell, context));
                        row.Children.Add(cell);
                    }
                }
                bool? wasCompact = null;
                void Fit(double width)
                {
                    bool compact = width < 72 + parallel.Count * 300;
                    if (wasCompact == compact) return;
                    wasCompact = compact;
                    row.RowDefinitions.Clear();
                    row.ColumnDefinitions.Clear();
                    if (!compact) row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
                    foreach (var clock in clockLabels) clock.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
                    for (int n = 0; n < (compact ? 1 : parallel.Count); n++)
                        row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
                    for (int n = 0; n < (compact ? cells.Count : times.Count + 1); n++)
                        row.RowDefinitions.Add(new() { Height = GridLength.Auto });
                    for (int n = 0; n < headings.Count; n++)
                    {
                        headings[n].Visibility = compact || headings[n].Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
                        Grid.SetColumn(headings[n], compact ? 0 : n + 1);
                    }
                    int nextRow = 0;
                    foreach (var cell in cells.OrderBy(c => c.Time).ThenBy(c => c.Track))
                    {
                        Grid.SetColumn(cell.Panel, compact ? 0 : cell.Track + 1);
                        Grid.SetRow(cell.Panel, compact ? nextRow++ : cell.Time + 1);
                        cell.Context.Visibility = compact && cell.Context.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                    }
                }
                Fit(results.ActualWidth);
                row.SizeChanged += (_, e) => Fit(e.NewSize.Width);
                dayPanel.Children.Add(row);
            }
            var scroller = Scroll(dayPanel);
            var schedule = SeparateScrollBar(scroller, "Scroll day schedule");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(scroller, "DaySchedule");
            var positionKey = (ev.Url, day);
            var restore = agendaOffsets.GetValueOrDefault(positionKey);
            scroller.Loaded += (_, _) =>
            {
                scroller.ChangeView(null, restore, null, true);
                if (reveal != null)
                    reveal.DispatcherQueue.TryEnqueue(() =>
                    {
                        HighlightDestination(reveal);
                        reveal.Focus(FocusState.Programmatic);
                        reveal.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
                        revealTalk = null;
                    });
            };
            scroller.ViewChanged += (_, _) =>
            {
                if (scroller.IsLoaded && ReferenceEquals(results.Content, schedule))
                    agendaOffsets[positionKey] = scroller.VerticalOffset;
            };
            results.Content = schedule;
        }
        Task Bulk(CancellationToken ct) => DownloadTalks(ev, displayTalks,
            AgendaQuery.Select(displayTalks, name, day, agendaFilter, query, bookmarks, counts.Keys), ct);

        var top = Column();
        if (name == "Agenda") AddCopyReview(top, ev);
        if (name == "Agenda" && slideOrigins.Count > 0)
            top.Children.Add(Btn("‹ Back to slide", ReturnToSlide));
        if (name == "Agenda")
        {
            var zone = new ComboBox
            {
                ItemsSource = new[] { "Event time", "Local time" },
                SelectedIndex = clock.UsesLocal ? 1 : 0,
            };
            zone.SelectionChanged += (_, _) =>
            {
                if (zone.SelectedIndex < 0 || !clock.CanConvert) return;
                Prefs = Prefs with { LocalAgendaTime = zone.SelectedIndex == 1 };
                SavePrefs();
                var visible = AgendaQuery.Select(displayTalks, name, day, agendaFilter, query, bookmarks, counts.Keys);
                var id = selectedAgendaTalk is { } selection && selection.Event == ev.Url
                    && visible.Any(t => t.Id == selection.Id) ? selection.Id : visible.FirstOrDefault()?.Id;
                var nextClock = new AgendaClock(ev.Zone, Prefs.LocalAgendaTime);
                if (nextClock.Follow(ev.Talks, id) is { } target)
                {
                    day = target.Day;
                    revealTalk = target.Id;
                }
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
            Named(zone, "Time zone");
            zone.IsEnabled = clock.CanConvert;
            Named(filter, "Agenda filter");
            Named(dates, "Conference day");
            var previous = IconButton(Symbol.Back, "Previous day", () => dates.SelectedIndex--);
            var next = IconButton(Symbol.Forward, "Next day", () => dates.SelectedIndex++);
            void DayButtons()
            {
                previous.IsEnabled = dates.SelectedIndex > 0;
                next.IsEnabled = dates.SelectedIndex >= 0 && dates.SelectedIndex < days.Count - 1;
            }
            dates.SelectionChanged += (_, _) =>
            {
                day = dates.SelectedIndex < 0 ? "" : days[dates.SelectedIndex];
                DayButtons();
                Populate();
            };
            DayButtons();
            var summary = Command("Latest agenda changes…", () => ShowAgendaChanges(ev.Url));
            var source = More("Conference actions",
                Command(AgendaSource.RefreshLabel(ev), () => RefreshAgenda(ev.Url)),
                Command("Download talks", () => Run(Bulk)),
                Command("Export event notes…", () => Run(ct => Export(null, ct))),
                Command("Open event in browser", () => Run(_ => Launch(ev.Url))),
                Command("Copy event URL", () => Copy(ev.Url)), summary);
            if (source.Flyout is MenuFlyout actions)
                actions.Opening += (_, _) =>
                {
                    summary.IsEnabled = Db.LastAgendaChanges(ev.Url) != null;
                    ToolTipService.SetToolTip(actions.Items[0], Db.LastAgendaUpdate(ev.Url).Age(DateTimeOffset.UtcNow));
                };
            source.Content = "Event actions  ▾";
            top.Spacing = 5;
            top.Children.Add(Caption(string.Join("  ·  ", new[] { AgendaSource.Indicator(ev), ev.Dates,
                clock.Label }.Where(v => v.Length > 0))));
            // Reserve both arrows before measuring the potentially long annotated date.
            var dayPicker = new Grid { ColumnSpacing = 8 };
            dayPicker.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            dayPicker.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            dayPicker.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            Grid.SetColumn(dates, 1);
            Grid.SetColumn(next, 2);
            dayPicker.Children.Add(previous);
            dayPicker.Children.Add(dates);
            dayPicker.Children.Add(next);
            top.Children.Add(Tools(dayPicker, zone, filter, source, resultCount));
        }
        else if (name == "Search")
        {
            search.TextChanged += (_, _) =>
            {
                if (query == search.Text) return;
                listPositions.Remove(listKey);
                query = search.Text;
                Populate();
            };
            top.Children.Add(search);
            top.Children.Add(resultCount);
            search.Loaded += (_, _) => search.Focus(FocusState.Programmatic);
        }
        else
            top.Children.Add(Btn("Export event notes…", () => Run(ct => Export(null, ct))));
        if (name != "Agenda") top.Children.Add(zoneLabel);
        Populate();
        refreshSyncedPage = () =>
        {
            // Day offsets already follow each agenda. Keep the live search
            // box and its selection intact when only the results change.
            if (name == "Agenda")
            {
                body.Content = AgendaPage(name);
                return;
            }
            ev = conference!;
            title.Text = name + " · " + ev.Title;
            bookmarks = Db.Bookmarks(ev.Url);
            counts = Db.Counts(ev.Url);
            clock = new AgendaClock(ev.Zone, Prefs.LocalAgendaTime);
            zoneLabel.Text = clock.Label;
            unavailable.Clear();
            displayTalks = ev.Talks.Select(Project).ToList();
            Populate((results.Content as ScrollViewer)?.VerticalOffset ?? 0);
        };
        return Sections(top, results);
    }

    private static ScrollViewer RestoredList(UIElement content, double offset)
    {
        var view = Scroll(content);
        if (offset > 0)
            view.Loaded += (_, _) => view.ChangeView(null, offset, null, true);
        return view;
    }

    private void OpenLinkedAgenda(Talk t, AgendaTarget target = AgendaTarget.Automatic)
    {
        var parentUrl = conference!.Url;
        Run(async ct =>
        {
            var route = await LinkedAgendaRoute.Resolve(t, parentUrl, target,
                parent => WithKey(() => Net.Event(parent, ct)));
            ct.ThrowIfCancellationRequested();
            if (route == null)
            {
                Details(t);
                Report("The session has no linked agenda URL.");
                return;
            }
            if (route.Target == AgendaTarget.IndicoInk)
                await LoadAddress(route.Url, false, ct);
            else
                await Launch(route.Url);
        }, "Opening linked agenda…");
    }

    internal DropDownButton DeckPicker(Talk talk, Material? viewing, string caption)
    {
        var menu = new MenuFlyout();
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            var preferred = DefaultDeck(talk)?.Url;
            foreach (var deck in talk.Materials.Where(m => m.IsSlide))
            {
                var label = (deck.Url == preferred ? "Default deck · " : "") + deck;
                var option = Command(label, () => SwitchWorkspace(talk, deck));
                if (deck.Url == viewing?.Url)
                {
                    option.Icon = new SymbolIcon(Symbol.Accept);
                    option.IsEnabled = false;
                }
                menu.Items.Add(option);
            }
            if (viewing != null && viewing.Url != preferred)
            {
                menu.Items.Add(new MenuFlyoutSeparator());
                menu.Items.Add(Command("Set as default", () => Run(_ =>
                {
                    Db.Select(new(conference!.Url, talk.Id, viewing.Url));
                    Report("Default deck · " + viewing);
                    return Task.CompletedTask;
                })));
            }
        };
        return Named(new DropDownButton
        {
            Content = new TextBlock { Text = caption, TextTrimming = TextTrimming.CharacterEllipsis },
            Flyout = menu, HorizontalAlignment = HorizontalAlignment.Left,
        }, "Choose slide deck for " + talk.Title);
    }

    internal Material? DefaultDeck(Talk t) => Db.DefaultDeck(conference!.Url, t);

    private void Details(Talk t, double restore = 0, bool revealDefault = false)
    {
        talk = t;
        title.Text = t.Title;
        var ev = conference!;
        selectedAgendaTalk = (ev.Url, t.Id);
        var clock = new AgendaClock(ev.Zone, Prefs.LocalAgendaTime);
        var shown = clock.Display(ev.Talks.FirstOrDefault(item => item.Id == t.Id) ?? t, out var failed);
        var marked = Db.Bookmarks(ev.Url).Contains(t.Id);
        var panel = Column(
            Btn("‹ Back to " + section, () => Show(section)),
            Label(
                string.Join(
                    "   ·   ",
                    new[] { shown.Start, failed ? clock.FallbackLabel : clock.Label, t.Session, t.Room, t.Speaker }.Where(s => s.Length > 0)
                ),
                16
            ),
            Tools(Btn(marked ? "★ Remove bookmark" : "☆ Bookmark", () => Run(_ =>
                {
                    Db.Bookmark(ev.Url, t.Id, !marked);
                    Details(t);
                    return Task.CompletedTask;
                })), Btn("Open notebook", () => Run(ct => OpenWorkspace(t, null, ct))), Btn("Export talk notes…", () => Run(ct => Export(t, ct))), Btn("Contribution URL", () => Run(_ => Launch(t.Url))), Btn("Copy URL", () => Copy(t.Url)))
        );
        if (t.LinkedAgenda.Length > 0 || t.Id.StartsWith("session/"))
            panel.Children.Add(Btn("Open linked agenda", () => OpenLinkedAgenda(t)));
        panel.Children.Add(TalkSyncWarning(ev.Url, t));
        if (t.Archived)
            panel.Children.Add(
                Label(
                    "This talk was removed from the source agenda. Its local notes are available."
                )
            );
        panel.Children.Add(Label("Slide materials", 20));
        var selected = DefaultDeck(t)?.Url;
        if (t.Materials.Count(m => m.IsSlide) > 1)
            panel.Children.Add(Caption("Opening slides keeps the default deck. Choose Set as default to change which deck opens from the talk title."));
        foreach (var m in t.Materials.OrderByDescending(m => m.Url == selected))
        {
            var b = new Book(ev.Url, t.Id, m.Url);
            var description =
                (m.Url == selected ? "Default deck · " : "") + m
                + (File.Exists(Db.CachePath(b)) ? "   ·   Available offline" : "");
            var materialHeading = Label(description, 16);
            if (m.Url == selected)
            {
                materialHeading.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                if (revealDefault)
                    materialHeading.Loaded += (_, _) => materialHeading.StartBringIntoView(
                        new BringIntoViewOptions { VerticalAlignmentRatio = 0, AnimationDesired = false });
            }
            var actions = Tools();
            if (m.IsSlide)
                actions.Children.Add(Btn("Open slides", () => Run(ct => OpenWorkspace(t, m, ct))));
            if (m.IsSlide && m.Url != selected)
                actions.Children.Add(Btn("Set as default", () => Run(_ =>
                {
                    Db.Select(b);
                    Details(t, revealDefault: true);
                    return Task.CompletedTask;
                })));
            if (m.IsSlide && File.Exists(Db.CachePath(b)))
                actions.Children.Add(
                    Btn("Check for updated slides", () => Run(ct => WithSlideRecovery(t, m, b, ct, () => CheckVersion(b, m, ct, t))))
                );
            actions.Children.Add(Btn(m.IsGoogle ? "Open original in browser" : "Open URL",
                () => Run(_ => Launch(m.Url))));
            actions.Children.Add(Btn("Copy URL", () => Copy(m.Url)));
            var versions = Column(materialHeading, actions);
            if (m.IsGoogle)
                versions.Children.Insert(1, Caption("Google Slides · IndicoInk opens a PDF snapshot. Changes to the original won’t appear until you check for updated slides."));
            foreach (var prior in Db.AnnotatedVersions(b)
                .Where(v => v.Version != Db.CachedVersion(b) || !File.Exists(Db.CachePath(v))))
            {
                var (pages, date) = Db.VersionDetails(prior);
                var available = date.HasValue;
                var versionLabel = prior.Version == Book.UnknownVersion ? "Original PDF version unknown"
                    : $"Annotated version {prior.Version![..10]}";
                var count = pages == 1 ? "1 annotated page" : $"{pages} annotated pages";
                var status = available ? $"Local PDF dated {date:d}" : "Original PDF unavailable";
                versions.Children.Add(Label($"{versionLabel} · {count} · {status}"));
                var options = Tools(Btn(available ? OpenMarked : OpenInk,
                    () => Run(ct => OpenWorkspace(t, m, ct, prior.Version, !available))));
                if (!available && prior.Version != Book.UnknownVersion)
                    options.Children.Add(Btn("Try downloading this version",
                        () => Run(ct => OpenWorkspace(t, m, ct, prior.Version))));
                versions.Children.Add(options);
            }
            panel.Children.Add(Surface(versions, 12));
        }
        if (!t.Materials.Any(m => m.IsSlide))
            panel.Children.Add(Label("No slide deck is attached. Use the notebook for this talk."));
        var view = RestoredList(panel, restore);
        body.Content = view;
        refreshSyncedPage = () =>
        {
            if (conference?.Talks.FirstOrDefault(item => item.Id == t.Id) is { } updated)
                Details(updated, view.VerticalOffset);
        };
    }

    private async Task CheckVersion(Book book, Material m, CancellationToken ct, Talk? details = null)
    {
        var current = Db.CachePath(book);
        if (!File.Exists(current))
            return;
        var candidate = Path.Combine(Path.GetDirectoryName(current)!, Guid.NewGuid().ToString("N") + ".pdf");
        try
        {
            Report("Checking " + m.Title + "…");
            await WithKey(() => Decks.FetchTo(book, m, candidate, ct));
            string digest = await Library.PdfHash(candidate, ct);
            var original = await Library.PdfHash(current, ct);
            if (digest == original)
            {
                Report("The cached slides are current.");
                return;
            }
            var selected = Db.CachedVersion(book);
            if (selected != null && original != selected)
                throw new InvalidDataException("The cached PDF differs from the selected version. Your annotations are unchanged.");
            var annotated = Db.Pages(Db.Open(book)).Count;
            var transfer = new CheckBox { Content = "Copy annotations to uniquely matching slides", IsChecked = false };
            if (annotated > 0 && !await Dialog("Use updated slides?",
                Column(Label($"The original PDF and its {annotated} annotated page(s) will remain available under {OpenMarked}."),
                    transfer, Caption("Only slides with the same size and identical rendering in both decks qualify. Changed or repeated slides and pages that already have notes need review.")),
                "Use updated slides", "Keep current slides"))
            {
                Report("Kept the annotated copy.");
                return;
            }
            Dictionary<int, int>? matches = null;
            if (transfer.IsChecked == true)
            {
                Report("Comparing slides…");
                matches = await SlideMatching.Compare(current, candidate, ct);
            }
            ct.ThrowIfCancellationRequested();
            if (selected == null)
                Db.BindCachedBook(book, current, original, adoptLegacy: true);
            var update = Db.ReplaceSlides(book, original, candidate, digest, matches);
            // Adopting a pre-versioned cache copies its file. Remove that duplicate
            // only after success, unless sync still owns unversioned annotations.
            if (selected == null && !Db.AnnotatedVersions(book).Any(v => v.Version == Book.UnknownVersion))
            {
                try { File.Delete(current); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    update = update with { CleanupPending = true };
                }
            }
            var summary = "Updated cached slides.";
            if (matches != null)
            {
                summary += $" Copied annotations from {update.Copied} page(s).";
                if (update.Review.Count > 0)
                    summary += " Review these original pages without a unique, empty match: " + string.Join(", ", update.Review) + ".";
            }
            if (update.CleanupPending) summary += " Could not remove the unused old PDF.";
            Report(summary);
            if (details != null) Details(details);
            var prior = Db.AnnotatedVersions(book).Where(v => v.Version != digest).ToList();
            if (prior.Count > 0 && conference?.Url == book.Event &&
                (details ?? conference.Talks.FirstOrDefault(t => t.Id == book.Talk)) is { } source)
                await Recovery(source, m, prior, "Updated slides", summary, ct);
        }
        finally
        {
            File.Delete(candidate);
        }
    }

    private async Task DownloadTalks(Conference ev, List<Talk> displayTalks, List<Talk> displayed, CancellationToken ct)
    {
        var version = navigationVersion;
        var choices = DownloadBatch.Choices(ev, displayTalks, day, displayed, Db.AvailableOffline);
        var scope = new ComboBox
        {
            Header = "Presentations",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = new[] { "Entire conference", "Current day", "Currently displayed talks" }
                .Select((name, i) => $"{name} ({choices[i].Total})").ToArray(),
            SelectedIndex = agendaFilter == "All" ? 0 : 2,
        };
        var summaryText = Label(choices[scope.SelectedIndex].Summary);
        scope.SelectionChanged += (_, _) =>
        {
            if (scope.SelectedIndex >= 0) summaryText.Text = choices[scope.SelectedIndex].Summary;
        };
        if (!await Dialog("Download talks", Column(scope, summaryText), "Download") || scope.SelectedIndex < 0)
            return;
        var batch = choices[scope.SelectedIndex];
        while (version == navigationVersion)
        {
            var failures = await batch.Attempt(async job =>
            {
                var book = new Book(ev.Url, job.Talk.Id, job.Deck.Url);
                await WithKey(() => Decks.Fetch(book, job.Deck, ct));
                if (!Db.AvailableOffline(book))
                    throw new IOException("The cached PDF cannot be read. Update the slides from talk details.");
            }, Report, ct);
            if (version != navigationVersion) return;
            if (failures.Count == 0)
            {
                Report($"{batch.Total} slide decks available offline.");
                return;
            }
            var summary = $"{batch.Available}/{batch.Total} decks available offline.";
            Report(summary);
            var list = Column(Label(summary));
            foreach (var failure in failures)
                list.Children.Add(Column(Label(failure.Job.Talk.Title + " · " + failure.Job.Deck.Title, 16),
                    Caption(failure.Message)));
            var details = Scroll(list);
            details.MaxHeight = Math.Max(120, root.ActualHeight * .5);
            if (!await Dialog("Downloads failed", details, "Retry failed", "Close")) return;
        }
    }

    private Task OpenWorkspace(Talk t, Material? material, CancellationToken ct,
        string? documentVersion = null, bool annotationsOnly = false, NotebookAnchor? tag = null)
    {
        Task Open() => OpenReader(t, material, ct, documentVersion, annotationsOnly, tag);
        return material == null || annotationsOnly ? Open()
            : WithSlideRecovery(t, material, new(conference!.Url, t.Id, material.Url), ct, Open);
    }

    private async Task OpenReader(Talk t, Material? material, CancellationToken ct,
        string? documentVersion, bool annotationsOnly, NotebookAnchor? tag)
    {
        var ev = conference!;
        var version = navigationVersion;
        var b = new Book(ev.Url, t.Id, material?.Url ?? Book.Notebook, documentVersion);
        string? path = null;
        if (material != null && !annotationsOnly)
        {
            Report((File.Exists(Db.CachePath(b)) ? "Opening " : "Downloading ") + material.Title + "…");
            path = await WithKey(async () =>
            {
                bool active = true;
                void Clear()
                {
                    active = false;
                    downloadBar.Visibility = Visibility.Collapsed;
                    downloadBar.Value = 0;
                }
                IProgress<(long Bytes, long? Total)> progress = new Progress<(long Bytes, long? Total)>(p =>
                {
                    // A queued callback may arrive after a retry, cancellation or cache bind.
                    if (!active || ct.IsCancellationRequested || version != navigationVersion) return;
                    var amount = $"{p.Bytes / 1048576.0:F1}";
                    if (p.Total is > 0)
                    {
                        amount += $" of {p.Total.Value / 1048576.0:F1}";
                        downloadBar.Value = Math.Min(1, (double)p.Bytes / p.Total.Value);
                        downloadBar.Visibility = Visibility.Visible;
                    }
                    var message = material.IsGoogle ? Slides.GoogleDownload : $"Downloading {material.Title}";
                    Report($"{message} · {amount} MB");
                });
                long last = 0;
                try
                {
                    return await Decks.Fetch(b, material, ct, (n, total) =>
                    {
                        if (last != 0 && n - last < 65536 && n != total) return;
                        last = n;
                        progress.Report((n, total));
                    }, () =>
                    {
                        Clear();
                        if (navigationVersion == version) Report("Opening " + material.Title + "…");
                    });
                }
                finally { Clear(); }
            });
            b = b with { Version = b.Version ?? Db.CachedVersion(b) };
        }
        ct.ThrowIfCancellationRequested();
        if (navigationVersion != version) return;
        var next = new Workspace(this, b, t, material, path) { RequestedTag = tag };
        try
        {
            await next.Initialize();
            ct.ThrowIfCancellationRequested();
        }
        catch
        {
            next.Dispose();
            throw;
        }
        if (navigationVersion != version)
        {
            next.Dispose();
            return;
        }
        if ((viewer is { } previous && !await previous.FinishReading())
            || navigationVersion != version || ct.IsCancellationRequested || closingReader)
        {
            next.Dispose();
            return;
        }
        viewer?.Dispose();
        viewer = next;
        talk = t;
        selectedAgendaTalk = (conference!.Url, t.Id);
        reader.Children.Clear();
        reader.Children.Add(next.Root);
        nav.Visibility = Visibility.Collapsed;
        reader.Visibility = Visibility.Visible;
        UpdateReaderPresentation();
        Report("");
    }

    internal void LoadReference(Workspace source, Material material, string? version, bool repair, NotebookAnchor? tag) => Run(async ct =>
    {
        var book = source.Book with { Deck = material.Url, Version = version };
        if (repair)
            await WithKey(async () => { await Decks.RepairReference(book, material, ct); return true; });
        else
            await WithKey(() => Decks.Fetch(book, material, ct));
        if (viewer == source) await OpenWorkspace(source.Talk, null, ct, tag: tag);
    });

    private string ReaderOrigin => section is "Search" or "Bookmarks" or "Annotated" ? section : "Agenda";

    internal string ReaderBackLabel => slideOrigins.Count > 0 ? "Back to slide" : "Back to " + ReaderOrigin.ToLowerInvariant();

    internal void BackToAgenda()
    {
        if (slideOrigins.Count > 0) ReturnToSlide();
        else Show(ReaderOrigin);
    }

    internal void SwitchWorkspace(Talk t, Material? m, NotebookAnchor? tag = null) => Run(async ct =>
    {
        viewer?.SavePosition();
        if (await Writes.Flush()) await OpenWorkspace(t, m, ct, tag: tag);
    }, m == null ? "Opening notebook…" : "Opening " + m.Title + "…");

    internal void ExportTalk(Talk t) => Run(ct => Export(t, ct));

    private FrameworkElement SettingsPage()
    {
        void OpenDataFolder() => Run(async _ =>
        {
            if (!await Launcher.LaunchFolderPathAsync(Db.Folder))
                Report("Could not open the folder. " + Db.Folder);
        });
        var local = Column(
            Label("Local data", 20),
            Label(Db.Folder),
            Btn("Open data folder", OpenDataFolder)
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
        local.Children.Add(logging);
        local.Children.Add(Caption(
            $"Records error types and timestamps in {DiagnosticLog.FileName} on this device to help diagnose problems. " +
            "No diagnostic information is automatically sent anywhere."));
        local.Children.Add(Btn("Open log folder", OpenDataFolder));
        var p = Column(Surface(local, 12), SyncSettings(), McpSettings());
        var palette = Tools();
        for (var i = 0; i < Prefs.Colors.Length; i++)
        {
            int slot = i;
            var button = new Button { Content = Swatch(Prefs.Colors[slot]) };
            void Describe() => Named(button, $"Edit color {slot + 1}, {ColorName(Prefs.Colors[slot])}");
            Describe();
            button.Click += async (_, _) =>
            {
                var picker = new ColorPicker { Color = InkColor(Prefs.Colors[slot]), IsAlphaEnabled = false };
                if (!await Dialog($"Pen color {slot + 1}", picker, "Save"))
                    return;
                var color = picker.Color;
                var hex = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
                var updated = (string[])Prefs.Colors.Clone();
                updated[slot] = hex;
                Prefs = Prefs with { Colors = updated };
                SavePrefs();
                button.Content = Swatch(hex);
                Describe();
            };
            palette.Children.Add(button);
        }
        p.Children.Add(Surface(Column(Label("Pen palette", 20), palette), 12));
        var keys = Column();
        p.Children.Add(new Expander { Header = "Indico API keys", Content = keys,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch });
        var origin = new TextBox
        {
            Header = "Indico site",
            PlaceholderText = "https://indico.cern.ch",
        };
        var secret = new PasswordBox { Header = "API key" };
        var savedKeys = Column();
        SavedKeys targets = new([]);
        var endpoint = new TextBox { Header = "Responses API base URL", Text = Prefs.Endpoint };
        var siteStatus = Caption("");
        var keyStatus = Caption("");
        var endpointStatus = Column();
        var modelStatus = Caption("");
        var token = new PasswordBox();
        Grid SavedRow(string target, bool ai)
        {
            var address = ai ? SavedKeys.Service(target) : target;
            var kind = ai ? "AI API key" : "Indico API key";
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            var name = Label(address);
            name.TextWrapping = TextWrapping.NoWrap;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            ToolTipService.SetToolTip(name, address);
            row.Children.Add(name);
            var delete = Named(Btn("Delete", () => Run(async _ =>
            {
                if (!await Dialog($"Delete saved {kind}?", $"Remove the key for {address} from Windows Credential Manager on this device?", "Delete"))
                    return;
                Credentials.Delete(target);
                RefreshKeys();
                Report($"Removed the {kind} for {address} from this device.");
            })), $"Delete {kind} for {address}");
            Grid.SetColumn(delete, 1);
            row.Children.Add(delete);
            return row;
        }
        void CheckSite()
        {
            var site = Links.Https(origin.Text.Trim());
            if (site == null)
                siteStatus.Text = origin.Text.Length == 0 ? "" : "Enter an HTTPS site.";
            else
                siteStatus.Text = targets.HasSite(site.GetLeftPart(UriPartial.Authority))
                    ? "Saving will replace the key for this site." : "No key saved for this site.";
        }
        void CheckEndpoint()
        {
            var url = Links.Web(endpoint.Text.Trim());
            var current = url == null ? null : targets.ForEndpoint(url);
            endpointStatus.Children.Clear();
            endpointStatus.Children.Add(Caption(url == null ? "Enter an HTTPS or loopback endpoint."
                : current == null ? "No AI API key saved for this service on this device."
                : "AI API key saved for this service on this device."));
            if (current != null)
                endpointStatus.Children.Add(SavedRow(current, true));
            token.Header = current == null ? "AI API key" : "Replace AI API key (leave blank to keep the saved key)";
            var others = Column();
            foreach (var service in targets.Services)
                if (service != current)
                    others.Children.Add(SavedRow(service, true));
            if (others.Children.Count != 0)
                endpointStatus.Children.Add(new Expander { Header = "Keys for other AI services", Content = others,
                    HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch });
        }
        void RefreshKeys()
        {
            targets = new(Credentials.Targets());
            savedKeys.Children.Clear();
            savedKeys.Children.Add(Caption(targets.Sites.Length == 0
                ? "No Indico API keys saved on this device."
                : "Indico API keys saved in Windows Credential Manager on this device"));
            foreach (var site in targets.Sites)
                savedKeys.Children.Add(SavedRow(site, false));
            CheckSite();
            CheckEndpoint();
        }
        origin.TextChanged += (_, _) => CheckSite();
        endpoint.TextChanged += (_, _) => CheckEndpoint();
        secret.PasswordChanged += (_, _) => keyStatus.Text = "";
        keys.Children.Add(savedKeys);
        keys.Children.Add(Label("Add or replace an Indico API key", 16));
        keys.Children.Add(origin);
        keys.Children.Add(siteStatus);
        keys.Children.Add(secret);
        keys.Children.Add(keyStatus);
        keys.Children.Add(
            Btn("Save Indico key", () =>
                Run(_ =>
                {
                    var site = Links.Https(origin.Text.Trim())?.GetLeftPart(UriPartial.Authority);
                    if (site == null)
                    {
                        siteStatus.Text = "Enter an HTTPS site.";
                        origin.Focus(FocusState.Programmatic);
                        return Task.CompletedTask;
                    }
                    if (string.IsNullOrWhiteSpace(secret.Password))
                    {
                        keyStatus.Text = "Enter an API key.";
                        secret.Focus(FocusState.Programmatic);
                        return Task.CompletedTask;
                    }
                    Credentials.Save(site, secret.Password.Trim());
                    secret.Password = "";
                    origin.Text = "";
                    RefreshKeys();
                    Report("Key saved to Windows Credential Manager.");
                    return Task.CompletedTask;
                })
            )
        );

        RefreshKeys();
        var extraction = Column();
        p.Children.Add(new Expander { Header = "Webpage agenda extraction", Content = extraction,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch });
        var model = new TextBox { Header = "Model", Text = Prefs.Model };
        model.TextChanged += (_, _) => modelStatus.Text = "";
        var effort = new ComboBox
        {
            Header = "Reasoning effort",
            ItemsSource = new[] { "none", "low", "medium", "high", "xhigh", "max" },
            SelectedItem = Prefs.Effort,
        };

        foreach (var c in new FrameworkElement[] { endpoint, endpointStatus, model, modelStatus, effort, token })
            extraction.Children.Add(c);
        extraction.Children.Add(
            Btn("Save extraction settings", () =>
                Run(_ =>
                {
                    var url = Links.Web(endpoint.Text.Trim());
                    if (url == null)
                    {
                        CheckEndpoint();
                        endpoint.Focus(FocusState.Programmatic);
                        return Task.CompletedTask;
                    }
                    if (string.IsNullOrWhiteSpace(model.Text))
                    {
                        modelStatus.Text = "Enter a model name.";
                        model.Focus(FocusState.Programmatic);
                        return Task.CompletedTask;
                    }
                    var updated = Prefs with
                    {
                        Endpoint = url.AbsoluteUri.TrimEnd('/'),
                        Model = model.Text.Trim(),
                        Effort = (string)effort.SelectedItem,
                    };
                    if (!string.IsNullOrWhiteSpace(token.Password))
                    {
                        Credentials.Save(WebAgenda.Key(updated), token.Password.Trim());
                        token.Password = "";
                        RefreshKeys();
                    }
                    Prefs = updated;
                    SavePrefs();
                    Report("Extraction settings saved.");
                    return Task.CompletedTask;
                })
            )
        );
        extraction.Children.Add(Btn("Restore AI confirmation prompts", () =>
        {
            Prefs = Prefs with { TrustedAgendaServices = [] };
            SavePrefs();
            Report("IndicoInk will ask before sending agendas to any AI service.");
        }));
        p.MaxWidth = 720;
        p.HorizontalAlignment = HorizontalAlignment.Left;
        return Scroll(p);
    }
}
