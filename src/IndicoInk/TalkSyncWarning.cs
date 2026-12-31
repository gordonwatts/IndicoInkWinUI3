using IndicoInk.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace IndicoInk;

public sealed partial class MainWindow
{
    private StackPanel? localOnlyList;
    private LocalOnlyTalk[] listedWarnings = [];
    private event Action? refreshTalkWarning;

    private void UpdateLocalOnlyList()
    {
        if (localOnlyList == null) return;
        var entries = Db.LocalOnlyTalks().ToArray();
        if (entries.SequenceEqual(listedWarnings) && entries.Length == localOnlyList.Children.Count) return;
        listedWarnings = entries;
        localOnlyList.Children.Clear();
        foreach (var entry in entries)
        {
            var row = Column(Label(entry.ConferenceTitle, 16));
            if (entry.Talk != "")
            {
                row.Children.Add(Label(entry.TalkTitle));
                row.Children.Add(Named(Btn("Open talk", () => Run(_ =>
                {
                    var saved = Db.Get(entry.Event);
                    var target = saved?.Talks.FirstOrDefault(t => t.Id == entry.Talk);
                    if (saved == null || target == null)
                    {
                        UpdateLocalOnlyList();
                        throw new InvalidOperationException("This talk is no longer available.");
                    }
                    // Follow the saved identity directly, without a download or refresh.
                    Db.Touch(saved.Url);
                    conference = saved;
                    day = DisplayTime(target, saved.Zone).Day;
                    query = "";
                    agendaFilter = "All";
                    revealTalk = target.Id;
                    Show("Agenda");
                    Details(DisplayTime(target, saved.Zone));
                    return Task.CompletedTask;
                })), $"Open talk {entry.TalkTitle} in {entry.ConferenceTitle}"));
            }
            row.Children.Add(Label(entry.Details));
            localOnlyList.Children.Add(row);
        }
    }

    internal FrameworkElement TalkSyncWarning(string url, Talk target)
    {
        var label = Label("");
        var notice = Scroll(label);
        notice.MaxHeight = 90;
        notice.Visibility = Visibility.Collapsed;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(
            label, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        // Coalesce edits and read outside the pen input path, including while paused.
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        void Queue()
        {
            timer.Stop();
            timer.Start();
        }
        timer.Tick += async (_, _) =>
        {
            timer.Stop();
            try
            {
                var changes = await OnSyncDatabase(db => db.LocalOnlyChanges(url, target.Id), CancellationToken.None);
                var text = string.Join(Environment.NewLine, changes.Select(c => c.Message));
                if (label.Text != text) label.Text = text;
                notice.Visibility = text == "" ? Visibility.Collapsed : Visibility.Visible;
            }
            catch (Microsoft.Data.Sqlite.SqliteException) { /* Retry on the next sync or edit. */ }
        };
        notice.Loaded += (_, _) =>
        {
            if (syncConnection == null) return;
            refreshTalkWarning += Queue;
            Queue();
        };
        notice.Unloaded += (_, _) =>
        {
            refreshTalkWarning -= Queue;
            timer.Stop();
        };
        return notice;
    }
}
