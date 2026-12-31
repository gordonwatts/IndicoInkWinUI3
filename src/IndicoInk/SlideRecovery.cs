using IndicoInk.Core;
using Microsoft.UI.Xaml.Controls;

namespace IndicoInk;

public sealed partial class MainWindow
{
    private const string OpenMarked = "Open marked-up version";
    private const string OpenInk = "Open ink and text";

    internal void ShowMarked(Talk talk, Material material, Book current) => Run(async ct =>
    {
        viewer?.SavePosition();
        if (!await Writes.Flush()) return;
        var others = Db.AnnotatedVersions(current).Where(v => v != current).ToList();
        await Recovery(talk, material, others, "Other marked-up versions", "", ct);
    });

    // The dialog runs within the existing operation. Starting a second Run
    // here would reject the action as busy, including on a failed download.
    private async Task<bool> Recovery(Talk talk, Material material, List<Book> revisions,
        string title, string message, CancellationToken ct, bool retry = false)
    {
        var version = navigationVersion;
        var panel = Column(Label(message));
        var dialog = new ContentDialog
        {
            XamlRoot = root.XamlRoot,
            Title = title,
            PrimaryButtonText = retry ? "Retry" : "",
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
            Content = Scroll(panel)
        };
        Book? chosen = null;
        bool inkOnly = false;
        foreach (var revision in revisions)
        {
            var (pages, date) = Db.VersionDetails(revision);
            var name = revision.Version == Book.UnknownVersion ? "Original PDF version unknown"
                : $"Version {revision.Version![..10]}";
            panel.Children.Add(Label($"{name} · {pages} annotated page(s)"));
            var actions = Tools();
            void Add(bool ink)
            {
                var button = new Button { Content = ink ? OpenInk : OpenMarked };
                button.Click += (_, _) =>
                {
                    chosen = revision;
                    inkOnly = ink;
                    dialog.Hide();
                };
                actions.Children.Add(button);
            }
            if (date.HasValue) Add(false);
            Add(true);
            panel.Children.Add(actions);
        }
        await dialogs.WaitAsync(ct);
        ContentDialogResult result;
        try { result = await dialog.ShowAsync(); }
        finally { dialogs.Release(); }
        ct.ThrowIfCancellationRequested();
        if (version != navigationVersion) return false;
        if (chosen != null)
            await OpenWorkspace(talk, material, ct, chosen.Version, inkOnly);
        return result == ContentDialogResult.Primary;
    }

    private async Task WithSlideRecovery(Talk talk, Material material, Book book, CancellationToken ct,
        Func<Task> attempt)
    {
        var version = navigationVersion;
        while (version == navigationVersion)
        {
            try
            {
                await attempt();
                return;
            }
            catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException))
            {
                if (version != navigationVersion || conference?.Url != book.Event) return;
                var revisions = Db.AnnotatedVersions(book);
                if (revisions.Count == 0) throw;
                Report(e.Message);
                if (!await Recovery(talk, material, revisions, "Couldn’t load slides", e.Message, ct, true))
                    return;
                ct.ThrowIfCancellationRequested();
            }
        }
    }
}
