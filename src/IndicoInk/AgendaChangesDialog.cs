using IndicoInk.Core;
using Microsoft.UI.Xaml.Controls;

namespace IndicoInk;

public sealed partial class MainWindow
{
    private Task ShowAgendaRemovals(Conference current, List<string> removed)
    {
        if (removed.Count == 0) return Task.CompletedTask;
        var content = Column(
            Label($"The source agenda for {current.Title} no longer includes these talks. Your saved slides and notes are still available. Find the talks in Search."),
            Label(string.Join("\n", removed.Select(name => "• " + name))));
        return Dialog("Talks removed from the agenda", new ScrollViewer { Content = content, MaxHeight = 400 }, "", "OK");
    }

    private async void ShowAgendaChanges(string url)
    {
        if (Db.LastAgendaChanges(url) is not { } summary) return;
        var content = Column(Caption(summary.Updated.ToLocalTime().ToString("g")));
        void Section(string title, List<string> names)
        {
            if (names.Count == 0) return;
            content.Children.Add(Label(title, 18));
            content.Children.Add(Label(string.Join("\n", names.Select(name => "• " + name))));
        }
        Section("Removed from the source agenda", summary.Removed);
        Section("Restored", summary.Restored);
        Section("Added", summary.Added);
        Section("Edited", summary.Edited);
        await Dialog("Latest agenda changes", new ScrollViewer { Content = content, MaxHeight = 400 }, "", "Close");
    }
}
