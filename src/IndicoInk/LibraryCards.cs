using IndicoInk.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace IndicoInk;

public sealed partial class MainWindow
{
    private ItemsRepeater? libraryCards;
    private ScrollViewer? libraryScroll;
    private TextBlock? libraryMessage;
    private CancellationTokenSource? libraryLoad;

    private sealed class ConferenceCardFactory(Func<ConferenceSummary, FrameworkElement> card) : IElementFactory
    {
        public UIElement GetElement(ElementFactoryGetArgs args) => card((ConferenceSummary)args.Data);
        public void RecycleElement(ElementFactoryRecycleArgs args) { }
    }

    private async void RefreshLibraryCards()
    {
        if (libraryCards == null || libraryMessage == null || libraryScroll == null)
            return;
        libraryLoad?.Cancel();
        using var load = new CancellationTokenSource();
        libraryLoad = load;
        var folder = Db.Folder;
        try
        {
            var cards = await Task.Run(() =>
            {
                using var db = new Library(folder, initialize: false);
                return db.Summaries(load.Token);
            }, load.Token);
            if (!load.IsCancellationRequested)
            {
                var offset = libraryScroll.VerticalOffset;
                libraryCards.ItemsSource = cards;
                if (offset > 0)
                {
                    libraryScroll.UpdateLayout();
                    libraryScroll.ChangeView(null, offset, null, true);
                }
                libraryMessage.Text = "Open a conference above to see it here.";
                libraryMessage.Visibility = cards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        catch (OperationCanceledException) when (load.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!load.IsCancellationRequested)
            {
                libraryMessage.Text = "Could not load conferences. " + ex.Message;
                libraryMessage.Visibility = Visibility.Visible;
            }
        }
        finally
        {
            if (libraryLoad == load)
                libraryLoad = null;
        }
    }
}
