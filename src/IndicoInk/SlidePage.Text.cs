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
        float x = (float)Math.Clamp(point.X / Frame.Width, 0, 1);
        float y = (float)Math.Clamp(point.Y / Frame.Height, 0, 1);
        var draft = new Mark(Mark.NewId(), workspace.Color, 1, [new(x, y)], "", .26f);
        var card = new NoteCard(this, null, draft);
        notes!.Children.Add(card);
        EditNote(card);
    }

    internal void RefitEditor() => activeNote?.Position();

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
        var text = card.Editor!.Text.ReplaceLineEndings("\n");
        if (card.Original == null) notes!.Children.Remove(card);
        if (save && !string.IsNullOrWhiteSpace(text))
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
        private FrameworkElement? body;
        private ScrollViewer? commands;

        internal NoteCard(SlidePage page, Mark? original, Mark draft)
        {
            this.page = page;
            Original = original;
            Draft = draft;
            CornerRadius = new CornerRadius(6);
            BorderThickness = new Thickness(1);
            BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["ControlStrokeColorDefaultBrush"];
            var paper = Artwork.NotePaper(System.Drawing.ColorTranslator.FromHtml(draft.Color));
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, paper.R, paper.G, paper.B));
            IsHitTestVisible = page.workspace.Tool != "Eraser";
            RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
            RowDefinitions.Add(new() { Height = GridLength.Auto });
            SizeChanged += (_, _) =>
            {
                Position();
                if (Editor != null && !Dragging)
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (Editor != null && page.activeNote == this)
                            StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
                    });
            };
            LostFocus += (_, _) => DispatcherQueue.TryEnqueue(() =>
            {
                if (Editor != null && page.activeNote == this && !Dragging && !ContainsFocus())
                    page.FinishText(true);
            });
        }

        private ScrollViewer EditCommands()
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            Button ActionButton(string name, Action action)
            {
                var button = new Button { Content = name, MinHeight = 40, Padding = new Thickness(6, 2, 6, 2) };
                button.Click += (_, _) => action();
                row.Children.Add(button);
                return MainWindow.Named(button, name + " note on " + page.PageName);
            }
            if (Original != null)
            {
                var delete = ActionButton("Delete", () =>
                {
                    page.FinishText(false);
                    page.Commit([new(page.Number, Original, null)]);
                });
                delete.Content = new FontIcon { Glyph = "\uE74D", FontSize = 16 };
                delete.Width = 40;
            }
            row.Children.Add(Handle("Drag", "⠿", false));
            ActionButton("Cancel", () => page.FinishText(false));
            ActionButton("Done", () => page.FinishText(true));
            row.Children.Add(Handle("Resize", "↔", true));
            return new ScrollViewer
            {
                Content = row, HorizontalScrollMode = ScrollMode.Enabled,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            };
        }

        internal void Position()
        {
            double w = page.Frame.Width, h = page.Frame.Height;
            if (!(w > 0 && h > 0)) return;
            Width = Math.Min(w, Math.Max(Editor == null ? 1 : 256, Draft.TextWidth * w));
            var viewport = page.workspace.EditorViewportHeight;
            MaxHeight = Editor == null || viewport <= 0 ? h : Math.Min(h, Math.Max(48, viewport - 12));
            if (body is ScrollViewer { Content: Button { Content: TextBlock text } } saved)
            {
                text.FontSize = Math.Max(10, .019 * w);
                saved.MaxHeight = Math.Max(1, h - 2);
            }
            if (Editor != null)
            {
                Editor.MaxHeight = Math.Max(1, MaxHeight - Math.Max(44, commands?.ActualHeight ?? 0) - 2);
                Editor.MinHeight = Math.Min(76, Editor.MaxHeight);
            }
            // Re-evaluate after text wrapping, a pane resize or a keyboard layout change.
            var at = Draft.Points[0];
            Canvas.SetLeft(this, Math.Clamp(at.X * w, 0, Math.Max(0, w - Width)));
            Canvas.SetTop(this, Math.Clamp(at.Y * h, 0, Math.Max(0, h - ActualHeight)));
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

        private Thumb Handle(string name, string glyph, bool sizing)
        {
            var thumb = MainWindow.Named(new Thumb
            {
                Width = 40, Height = 40, IsTabStop = true,
                Template = (ControlTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load(
                    $"""<ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="Thumb"><Grid Background="Transparent"><TextBlock Text="{glyph}" Foreground="DimGray" HorizontalAlignment="Center" VerticalAlignment="Center"/></Grid></ControlTemplate>""")
            }, name + " note on " + page.PageName);
            thumb.DragStarted += (_, _) => Dragging = true;
            thumb.DragDelta += (_, e) => Adjust(sizing, e.HorizontalChange, e.VerticalChange);
            thumb.DragCompleted += (_, _) =>
            {
                Dragging = false;
                Editor?.Focus(FocusState.Programmatic);
            };
            thumb.KeyDown += (_, e) =>
            {
                if (e.Key is not (VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down)) return;
                Adjust(sizing, e.Key == VirtualKey.Left ? -4 : e.Key == VirtualKey.Right ? 4 : 0,
                    e.Key == VirtualKey.Up ? -4 : e.Key == VirtualKey.Down ? 4 : 0);
                e.Handled = true;
            };
            return thumb;
        }

        private void Adjust(bool sizing, double dx, double dy)
        {
            double w = page.Frame.Width, h = page.Frame.Height;
            if (!(w > 0 && h > 0)) return;
            if (sizing)
                Draft = Draft with { TextWidth = (float)Math.Clamp((Width + dx) / w, .12, 1) };
            else
                Draft = Draft with { Points = [new(
                    (float)Math.Clamp((Canvas.GetLeft(this) + dx) / w, 0, Math.Max(0, 1 - Width / w)),
                    (float)Math.Clamp((Canvas.GetTop(this) + dy) / h, 0, Math.Max(0, 1 - ActualHeight / h)))] };
            Position();
        }

        private void Body(FrameworkElement element)
        {
            if (body != null) Children.Remove(body);
            if (commands != null) Children.Remove(commands);
            body = element;
            Children.Add(element);
            commands = Editor == null ? null : EditCommands();
            if (commands != null)
            {
                SetRow(commands, 1);
                Children.Add(commands);
            }
            Position();
        }

        internal void ShowText()
        {
            Draft = Original!;
            Editor = null;
            var button = new Button
            {
                Content = new TextBlock { Text = Draft.Text, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Colors.Black),
                    FontSize = Math.Max(10, .019 * page.Frame.Width) },
                Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0),
                Padding = new Thickness(3, 5, 3, 5), MinWidth = 0,
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
            };
            AutomationProperties.SetName(button, Draft.Text);
            button.Click += (_, _) => page.EditNote(this);
            Body(new ScrollViewer
            {
                Content = button, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            });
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
            ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
            Editor = box;
            Body(box);
            box.Focus(FocusState.Programmatic);
            box.SelectionStart = box.Text.Length;
        }
    }
}
