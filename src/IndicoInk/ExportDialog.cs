using IndicoInk.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace IndicoInk;

public sealed partial class MainWindow
{
    private readonly Microsoft.UI.Xaml.Controls.Button openExportFolder = new()
    {
        Content = "Open folder",
        Visibility = Microsoft.UI.Xaml.Visibility.Collapsed,
    };

    private async Task Export(Talk? only, CancellationToken ct)
    {
        viewer?.SaveText();
        if (!await Writes.Flush()) return;
        var ev = conference!;
        var books = await NotesExport.Read(Db, ev, only, ct);
        if (books.Count == 0)
        {
            Report("There are no annotated slides or note pages to export.");
            return;
        }
        var plan = only == null ? await ChooseExport(ev, books) : new NotesExport(books, new());
        if (plan == null) return;
        var name = ExportName.Markdown(ev.Title, ev.Dates, only?.Title);
        var scope = only == null ? "event" : "talk";
        var path = await SavePath(name, ".md",
            $"Export {scope} notes as Markdown with selected annotations");
        if (path == null)
            return;
        await plan.WriteMarkdown(Db, ev, path, Report, ct);
        if (only == null) Db.Setting(ExportContents.Key, plan.Contents);
        Report("Exported " + path);
        openExportFolder.Tag = Path.GetDirectoryName(path);
        openExportFolder.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
    }

    private async Task<NotesExport?> ChooseExport(Conference ev, List<ExportBook> books)
    {
        var talks = ev.Talks.Select(t => DisplayTime(t, ev.Zone)).ToList();
        var today = talks.Where(t => t.Day == day).ToList();
        var displayed = AgendaQuery.Select(talks, section, day, agendaFilter, query, Db.Bookmarks(ev.Url), Db.Counts(ev.Url).Keys);
        var filtered = section != "Agenda" || agendaFilter != "All";
        var entire = new RadioButton { IsChecked = !filtered };
        var current = new RadioButton();
        var visible = new RadioButton { IsChecked = filtered };

        var saved = Db.Setting<ExportContents>(ExportContents.Key) ?? new();
        var backgrounds = new CheckBox { Content = "Slide backgrounds", IsChecked = saved.Backgrounds };
        var notebooks = new CheckBox { Content = "Notebook pages", IsChecked = saved.Notebooks };
        var previous = new CheckBox { Content = "Previous marked-up versions", IsChecked = saved.Previous };
        var removed = new CheckBox { Content = "Removed talks", IsChecked = saved.Removed };
        var summary = Caption("");
        var options = new Expander
        {
            Header = Column(Label("Include in export", 15), summary),
            Content = Column(backgrounds, notebooks, previous, removed),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var preview = Label("", 15);
        var warning = Caption("");
        var dialog = new ContentDialog
        {
            XamlRoot = root.XamlRoot,
            Title = "Export event notes",
            Content = Column(entire, current, visible, preview, warning, options),
            PrimaryButtonText = "Export",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };

        NotesExport? selection = null;
        void Update()
        {
            var contents = new ExportContents(backgrounds.IsChecked == true, notebooks.IsChecked == true,
                previous.IsChecked == true, removed.IsChecked == true);
            NotesExport Scope(RadioButton button, string name, List<Talk> scope)
            {
                var plan = NotesExport.Select(books, scope, contents);
                button.Content = $"{name} · {plan.Talks} annotated {(plan.Talks == 1 ? "talk" : "talks")}";
                return plan;
            }
            var all = Scope(entire, "Entire conference", talks);
            var date = Scope(current, "Current day", today);
            var shown = Scope(visible, "Currently displayed talks", displayed);
            selection = visible.IsChecked == true ? shown : current.IsChecked == true ? date : all;
            dialog.IsPrimaryButtonEnabled = selection.Talks > 0;
            var missing = selection.Missing;
            preview.Text = selection.Talks == 0 ? "No annotations in this selection." :
                $"Annotated slides: {selection.SlidesCount} · Notebook pages: {selection.NotebookPages}\n" +
                (contents.Backgrounds && selection.SlidesCount > missing
                    ? "Includes full slide images and source links."
                    : "Includes source links. No slide backgrounds.");
            warning.Visibility = missing == 0 ? Visibility.Collapsed : Visibility.Visible;
            warning.Text = $"Unavailable slide backgrounds: {missing}. Ink and text will still be exported.";
            var included = new[] { backgrounds, notebooks, previous, removed }
                .Where(c => c.IsChecked == true).Select(c => c.Content.ToString()).ToList();
            summary.Text = included.Count == 0 ? "Current slide annotations only" : string.Join(", ", included);
        }
        foreach (var button in new[] { entire, current, visible })
            button.Checked += (_, _) => Update();
        foreach (var option in new[] { backgrounds, notebooks, previous, removed })
        {
            option.Checked += (_, _) => Update();
            option.Unchecked += (_, _) => Update();
        }
        Update();
        await dialogs.WaitAsync();
        try
        {
            return await dialog.ShowAsync() == ContentDialogResult.Primary ? selection : null;
        }
        finally
        {
            dialogs.Release();
        }
    }
}
