using IndicoInk.Core;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;

namespace IndicoInk;

internal sealed partial class SlidePage
{
    private Canvas? notes;
    private PlacementButton? placement;
    private readonly Dictionary<string, NoteCard> cards = [];
    private NoteCard? activeNote;

    // A pointer supplies page coordinates. Keyboard and accessibility activation
    // place the editor in the middle of the currently visible part of this page.
    private sealed class PlacementButton : Button
    {
        private readonly SlidePage page;
        private static readonly ControlTemplate SurfaceTemplate = (ControlTemplate)
            Microsoft.UI.Xaml.Markup.XamlReader.Load(
                """<ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="Button"><Border Background="Transparent"/></ControlTemplate>""");

        internal PlacementButton(SlidePage page)
        {
            this.page = page;
            HorizontalAlignment = HorizontalAlignment.Stretch;
            VerticalAlignment = VerticalAlignment.Stretch;
            Template = SurfaceTemplate;
            ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.IBeam);
            AutomationProperties.SetName(this, "Place text on " + page.PageName);
            Click += (_, _) =>
            {
                var viewport = page.workspace.RollBounds(page.Frame);
                page.PlaceText(new Point(viewport.X + viewport.Width / 2, viewport.Y + viewport.Height / 2));
            };
        }

        protected override void OnPointerPressed(PointerRoutedEventArgs e)
        {
            var point = e.GetCurrentPoint(this);
            if (!point.IsInContact || point.Properties.IsRightButtonPressed) return;
            e.Handled = true;
            page.PlaceText(point.Position);
        }
    }

    private string PageName => (workspace.IsReference ? "reference slide " : "page ") + Number;

    private void AttachNotes()
    {
        placement = new PlacementButton(this);
        Frame.Children.Insert(Frame.Children.IndexOf(hotspots!), placement);
        notes = new Canvas();
        Frame.Children.Add(notes);
        UpdateTool();
    }

    internal void UpdateTool()
    {
        if (placement != null)
            placement.Visibility = workspace.Tool == "Text" ? Visibility.Visible : Visibility.Collapsed;
        foreach (var card in cards.Values)
            card.IsHitTestVisible = workspace.Tool != "Eraser";
    }

    private void ResetNotes()
    {
        notes?.Children.Clear();
        cards.Clear();
    }

    private void SizeNotes()
    {
        foreach (var card in cards.Values) card.Position();
        if (activeNote is { Original: null }) activeNote.Position();
    }

    private NoteCard AddCard(Mark mark)
    {
        var card = new NoteCard(this, mark, mark);
        cards.Add(mark.Id, card);
        notes!.Children.Add(card);
        card.ShowText();
        return card;
    }

    private void PlaceText(Point point)
    {
        if (workspace.TextPage is SlidePage editing)
        {
            editing.FinishText(true);
            return;
        }
        float x = (float)Math.Clamp(point.X / Frame.Width, 0, .88);
        float y = (float)Math.Clamp(point.Y / Frame.Height, 0, Math.Max(0, 1 - 40 / Frame.Height));
        var draft = new Mark(Mark.NewId(), "#202124", 1, [new(x, y)], "", Math.Min(.26f, 1 - x));
        var card = new NoteCard(this, null, draft);
        notes!.Children.Add(card);
        EditNote(card);
    }

    private void EditNote(NoteCard card)
    {
        if (activeNote == card) return;
        workspace.TextPage?.FinishText(true);
        workspace.TextPage = this;
        activeNote = card;
        card.StartEditing();
    }

    internal void FinishText(bool save)
    {
        var card = activeNote;
        if (card == null) return;
        activeNote = null;
        workspace.TextPage = null;
        var text = card.Editor!.Text.ReplaceLineEndings("\n").Trim();
        if (card.Original == null) notes!.Children.Remove(card);
        if (save && text.Length > 0)
        {
            var next = card.Draft with { Text = text };
            if (card.Original != next)
            {
                Commit([new(Number, card.Original, next)]);
                return;
            }
        }
        if (card.Original != null) card.ShowText();
    }

    private sealed class NoteCard : Grid
    {
        private readonly SlidePage page;
        internal Mark? Original { get; }
        internal Mark Draft { get; private set; }
        internal TextBox? Editor { get; private set; }
        internal bool Dragging { get; private set; }
        private readonly Thumb move, resize;
        private readonly Button delete;
        private FrameworkElement? body;
        private bool hovered;

        internal NoteCard(SlidePage page, Mark? original, Mark draft)
        {
            this.page = page;
            Original = original;
            Draft = draft;
            CornerRadius = new CornerRadius(6);
            BorderThickness = new Thickness(1);
            BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["ControlStrokeColorDefaultBrush"];
            Background = new SolidColorBrush(Colors.FloralWhite);
            var c = MainWindow.InkColor(draft.Color);
            if (.299 * c.R + .587 * c.G + .114 * c.B > 180)
                Background = new SolidColorBrush(Colors.DarkSlateGray);
            IsHitTestVisible = page.workspace.Tool != "Eraser";
            foreach (var width in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto })
                ColumnDefinitions.Add(new() { Width = width });
            move = Handle("Drag", "⠿", false);
            resize = Handle("Resize", "↔", true);
            delete = new Button
            {
                Content = new FontIcon { Glyph = "\uE74D", FontSize = 12 }, MinWidth = 0,
                Padding = new Thickness(2), Width = 22, Height = 24, VerticalAlignment = VerticalAlignment.Top
            };
            MainWindow.Named(delete, "Delete note on " + page.PageName);
            delete.Click += (_, _) =>
            {
                if (Original == null) return;
                if (page.activeNote == this) page.FinishText(false);
                page.Commit([new(page.Number, Original, null)]);
            };
            Children.Add(move);
            SetColumn(delete, 2);
            Children.Add(delete);
            SetColumn(resize, 3);
            Children.Add(resize);
            PointerEntered += (_, _) => { hovered = true; Reveal(); };
            PointerExited += (_, _) => { hovered = false; Reveal(); };
            GotFocus += (_, _) => Reveal();
            LostFocus += (_, _) => DispatcherQueue.TryEnqueue(() =>
            {
                if (Editor != null && page.activeNote == this && !Dragging && !ContainsFocus())
                    page.FinishText(true);
                Reveal();
            });
            Position();
        }

        internal void Position()
        {
            Width = Math.Max(1, Draft.TextWidth * page.Frame.Width);
            if (body is Button { Content: TextBlock text })
                text.FontSize = Math.Max(10, .019 * page.Frame.Width);
            Canvas.SetLeft(this, Draft.Points[0].X * page.Frame.Width);
            Canvas.SetTop(this, Draft.Points[0].Y * page.Frame.Height);
        }

        private bool ContainsFocus()
        {
            if (XamlRoot == null) return false;
            var element = FocusManager.GetFocusedElement(XamlRoot) as DependencyObject;
            while (element != null)
            {
                if (element == this) return true;
                element = VisualTreeHelper.GetParent(element);
            }
            return false;
        }

        private void Reveal()
        {
            bool show = hovered || Editor != null || ContainsFocus();
            move.Opacity = delete.Opacity = show ? 1 : 0;
            move.Visibility = delete.Visibility = Original == null ? Visibility.Collapsed : Visibility.Visible;
            resize.Visibility = Editor != null ? Visibility.Visible : Visibility.Collapsed;
        }

        private Thumb Handle(string name, string glyph, bool sizing)
        {
            var thumb = MainWindow.Named(new Thumb
            {
                Width = 18, MinHeight = 24, IsTabStop = true,
                Template = (ControlTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load(
                    $"""<ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="Thumb"><Grid Background="Transparent"><TextBlock Text="{glyph}" Foreground="DimGray" HorizontalAlignment="Center" VerticalAlignment="Center"/></Grid></ControlTemplate>""")
            }, name + " note on " + page.PageName);
            thumb.DragStarted += (_, _) => Dragging = true;
            thumb.DragDelta += (_, e) => Adjust(sizing, e.HorizontalChange, e.VerticalChange);
            thumb.DragCompleted += (_, _) =>
            {
                Dragging = false;
                if (Editor != null) Editor.Focus(FocusState.Programmatic);
                else SaveMove();
            };
            thumb.KeyDown += (_, e) =>
            {
                if (e.Key is not (VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down)) return;
                Adjust(sizing, e.Key == VirtualKey.Left ? -4 : e.Key == VirtualKey.Right ? 4 : 0,
                    e.Key == VirtualKey.Up ? -4 : e.Key == VirtualKey.Down ? 4 : 0);
                if (Editor == null) SaveMove();
                e.Handled = true;
            };
            return thumb;
        }

        private void Adjust(bool sizing, double dx, double dy)
        {
            var at = Draft.Points[0];
            if (sizing)
                Draft = Draft with { TextWidth = (float)Math.Clamp(Draft.TextWidth + dx / page.Frame.Width,
                    .12, Math.Max(.12, Math.Min(.8, 1 - at.X))) };
            else
                Draft = Draft with { Points = [new((float)Math.Clamp(at.X + dx / page.Frame.Width, 0, Math.Max(0, 1 - Draft.TextWidth)),
                    (float)Math.Clamp(at.Y + dy / page.Frame.Height, 0, .98))] };
            Position();
        }

        private void SaveMove()
        {
            if (Original != null && Original != Draft)
                page.Commit([new(page.Number, Original, Draft)]);
        }

        private void Body(FrameworkElement element)
        {
            if (body != null) Children.Remove(body);
            body = element;
            SetColumn(element, 1);
            Children.Add(element);
            Reveal();
        }

        internal void ShowText()
        {
            Draft = Original!;
            Editor = null;
            var button = new Button
            {
                Content = new TextBlock { Text = Draft.Text, TextWrapping = TextWrapping.Wrap, Foreground = Brush(Draft.Color),
                    FontSize = Math.Max(10, .019 * page.Frame.Width) },
                Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0),
                Padding = new Thickness(3, 5, 3, 5), MinWidth = 0,
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
            };
            AutomationProperties.SetName(button, Draft.Text);
            button.Click += (_, _) => page.EditNote(this);
            Body(button);
            Position();
        }

        internal void StartEditing()
        {
            var box = new TextBox
            {
                AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinWidth = 0, MinHeight = 76,
                Padding = new Thickness(4), Text = Draft.Text ?? "",
            };
            AutomationProperties.SetName(box, "Note text on " + page.PageName);
            box.PreviewKeyDown += (_, e) =>
            {
                bool enter = e.Key == VirtualKey.Enter && !InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift)
                    .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
                if (!enter && e.Key != VirtualKey.Escape) return;
                e.Handled = true;
                page.FinishText(enter);
            };
            Editor = box;
            Body(box);
            box.Focus(FocusState.Programmatic);
            box.SelectionStart = box.Text.Length;
        }
    }
}
