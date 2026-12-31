using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using static IndicoInk.MainWindow;

namespace IndicoInk;

internal sealed partial class Workspace
{
    private string lastFind = "";

    internal async Task Find(CancellationToken ct)
    {
        if (!await FinishReading() || disposed) return;
        var folder = Host.Db.Folder;
        int count = pages.Count;
        var index = await Task.Run(() => ReaderSearch.Read(folder, Id, Book.IsNotebook, path, count, ct), ct);
        if (disposed || ct.IsCancellationRequested) return;
        var result = await Host.FindDialog(index, Book.IsNotebook, lastFind);
        lastFind = result.Query;
        if (disposed || result.Match is not { } hit) return;
        OpenReference(hit.Page);
        if (hit.At is { } at)
        {
            var frame = pages[hit.Page - 1].Frame;
            var scale = scroll.ZoomFactor;
            scroll.ChangeView(Math.Max(0, frame.Width * at.X * scale - 24),
                Math.Max(0, (PageTop(hit.Page) + frame.Height * at.Y) * scale - 24), null, true);
        }
        else scroll.ChangeView(0, PageTop(hit.Page), 1, true);
    }
}

public sealed partial class MainWindow
{
    internal async Task<(string Query, ReaderMatch? Match)> FindDialog(
        ReaderSearch index, bool notebook, string query)
    {
        var box = Named(new TextBox { Text = query, PlaceholderText = notebook
            ? "Search typed notebook entries" : "Search slide text and typed notes" }, "Find text");
        var status = Caption("");
        var results = Named(new ListView { MaxHeight = 270, IsItemClickEnabled = true }, "Matches");
        var dialog = new ContentDialog
        {
            XamlRoot = root.XamlRoot,
            Title = notebook ? "Find in notebook" : "Find in presentation",
            Content = Column(box, status, results),
            PrimaryButtonText = "Go to match",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        void RefreshMatches()
        {
            var hits = index.Find(box.Text).ToList();
            results.ItemsSource = hits;
            results.SelectedIndex = hits.Count == 0 ? -1 : 0;
            dialog.IsPrimaryButtonEnabled = hits.Count > 0;
            status.Text = (string.IsNullOrWhiteSpace(box.Text) ? "Enter text to find."
                : hits.Count == 0 ? "No matches." : $"{hits.Count} matching items.")
                + (index.Incomplete ? " Some slide text could not be read." : "");
        }
        ReaderMatch? chosen = null;
        results.ItemClick += (_, e) => { chosen = (ReaderMatch)e.ClickedItem; dialog.Hide(); };
        box.TextChanged += (_, _) => RefreshMatches();
        dialog.Opened += (_, _) => { box.Focus(FocusState.Keyboard); box.SelectAll(); };
        bool conferenceSearch = false;
        var accelerator = new KeyboardAccelerator
        {
            Key = VirtualKey.F, Modifiers = VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift,
        };
        accelerator.Invoked += (_, e) => { e.Handled = true; conferenceSearch = true; dialog.Hide(); };
        dialog.KeyboardAccelerators.Add(accelerator);
        RefreshMatches();
        await dialogs.WaitAsync();
        try
        {
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                chosen = results.SelectedItem as ReaderMatch;
        }
        finally { dialogs.Release(); }
        if (conferenceSearch) Show("Search");
        return (box.Text, chosen);
    }
}
