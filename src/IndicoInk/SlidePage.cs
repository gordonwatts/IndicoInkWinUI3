using IndicoInk.Core;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.Data.Pdf;
using Windows.Foundation;

namespace IndicoInk;

internal sealed partial class SlidePage
{
    private readonly Workspace workspace;
    private readonly double ratio;
    internal readonly Grid Frame = new() { Background = new SolidColorBrush(Colors.White) };
    internal int Number { get; }
    private Canvas? ink;
    private Canvas? hotspots;
    private Image? image;
    private List<Mark> marks = [];
    private readonly Dictionary<string, List<FrameworkElement>> visuals = [];
    private uint loadedWidth;
    private uint? pointer;
    private int unsaved;
    internal bool HasPointer => pointer.HasValue;
    private bool penContact;
    private List<Sample> points = [];
    private readonly List<Edit> erased = [];
    private Canvas? preview;
    private Action? pendingTap;
    private Point pressPosition;
    private bool placing;
    private bool erasing;
    private Point? panPosition;
    internal SlidePage(Workspace w, int n, double ratio)
    {
        workspace = w;
        Number = n;
        this.ratio = ratio;
        Surface = w.Book.IsNotebook ? WithMargin() : Frame;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(Frame, "Slide " + n);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(Frame, "SlidePage" + n);
    }

    internal void Size(double width)
    {
        if (Math.Abs(Frame.Width - width) < .5)
            return;
        Frame.Width = width;
        Frame.Height = width * ratio;
        if (tagScroll != null) tagScroll.Height = Frame.Height;
        Frame.Clip = new RectangleGeometry { Rect = new Rect(0, 0, width, Frame.Height) };
        if (ink != null)
        {
            Draw();
            PositionLinks();
            SizeNotes();
        }
    }

    internal async Task Load(PdfDocument? pdf, uint width)
    {
        if (ink == null)
        {
            image = new Image { Stretch = Stretch.Fill, IsHitTestVisible = false };
            Frame.Children.Add(image);
            ink = new Canvas { Background = new SolidColorBrush(Colors.Transparent) };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(
                ink,
                "InkPage" + Number
            );
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(
                ink,
                Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Content
            );
            Frame.Children.Add(ink);
            ink.PointerPressed += Pressed;
            ink.PointerMoved += Moved;
            ink.PointerReleased += Released;
            ink.PointerCaptureLost += Lost;
            ink.PointerCanceled += Lost;
            ink.Tapped += (_, e) =>
            {
                if (e.PointerDeviceType == PointerDeviceType.Touch && workspace.Tool == "Eraser")
                {
                    EraseTap(e.GetPosition(Frame));
                    e.Handled = true;
                }
            };
            hotspots = new Canvas();
            foreach (var link in workspace.LinksOn(Number))
            {
                var button = MainWindow.Named(new PaperButton(this)
                {
                    Tag = link.Area, Padding = new Thickness(0), MinHeight = 0, MinWidth = 0,
                    Background = new SolidColorBrush(Colors.Transparent),
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["AccentTextFillColorPrimaryBrush"],
                    Flyout = workspace.LinkActions(link),
                }, "Link on slide " + Number + ": " + link.Label);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(button,
                    $"Slide{Number}Link{hotspots.Children.Count + 1}");
                ToolTipService.SetToolTip(button, link.Url);
                button.RightTapped += (_, e) =>
                {
                    if (e.PointerDeviceType != PointerDeviceType.Pen && workspace.Tool != "Eraser")
                        button.Flyout.ShowAt(button);
                    e.Handled = true;
                };
                hotspots.Children.Add(button);
            }
            PositionLinks();
            Frame.Children.Add(hotspots);
            if (workspace.Book.IsNotebook)
            {
                var footer = MainWindow.Label("Page " + Number, 12);
                footer.Foreground = new SolidColorBrush(Colors.DimGray);
                footer.HorizontalAlignment = HorizontalAlignment.Right;
                footer.VerticalAlignment = VerticalAlignment.Bottom;
                footer.Margin = new Thickness(8);
                footer.IsHitTestVisible = false;
                Frame.Children.Add(footer);
            }
            AttachNotes();
            Reload();
        }
        if (pdf == null || loadedWidth == width)
            return;
        var target = image;
        using var stream = await Slides.Render(pdf, Number, width);
        var bitmap = new BitmapImage();
        await bitmap.SetSourceAsync(stream);
        if (target == image && target != null)
        {
            target.Source = bitmap;
            loadedWidth = width;
        }
    }

    private void PositionLinks()
    {
        if (hotspots == null)
            return;
        foreach (Button button in hotspots.Children)
        {
            var area = (Rect)button.Tag;
            Canvas.SetLeft(button, area.X * Frame.Width);
            Canvas.SetTop(button, area.Y * Frame.Height);
            button.Width = area.Width * Frame.Width;
            button.Height = area.Height * Frame.Height;
        }
    }

    internal void Reload()
    {
        if (ink != null)
        {
            ResetNotes();
            marks = workspace.Book.IsNotebook ? workspace.Host.Db.NotebookMarks(workspace.Id, Number)
                : workspace.Host.Db.Marks(workspace.Id, Number);
            Draw();
        }
    }

    internal void Release()
    {
        if (ink == null || unsaved > 0 || pointer != null || activeNote != null || cards.Values.Any(c => c.Dragging))
            return;
        ink.PointerPressed -= Pressed;
        ink.PointerMoved -= Moved;
        ink.PointerReleased -= Released;
        ink.PointerCaptureLost -= Lost;
        ink.PointerCanceled -= Lost;
        ResetNotes();
        notes = null;
        placement = null;
        hotspots = null;
        Frame.Children.Clear();
        margin?.Children.Clear();
        visuals.Clear();
        image = null;
        ink = null;
        marks = [];
        loadedWidth = 0;
    }

    private static SolidColorBrush Brush(string hex)
    {
        var c = System.Drawing.ColorTranslator.FromHtml(hex);
        return new(Windows.UI.Color.FromArgb(255, c.R, c.G, c.B));
    }

    private void Draw()
    {
        if (ink == null)
            return;
        ink.Children.Clear();
        visuals.Clear();
        foreach (var mark in marks)
            DrawMark(mark);
        RefreshTags();
    }

    private void RemoveVisual(string id)
    {
        if (cards.Remove(id, out var card)) notes?.Children.Remove(card);
        if (ink != null && visuals.Remove(id, out var elements))
            foreach (var element in elements)
                ink.Children.Remove(element);
    }

    private void DrawMark(Mark m)
    {
        if (ink == null || m.Points.Count == 0)
            return;
        var w = (float)Frame.Width;
        var h = (float)Frame.Height;
        var elements = new List<FrameworkElement>(3);
        visuals[m.Id] = elements;
        void Add(FrameworkElement item)
        {
            ink.Children.Add(item);
            elements.Add(item);
        }
        var p = m.Points[0];
        var color = Brush(m.Color);
        if (m.Text != null)
        {
            if (!cards.ContainsKey(m.Id)) AddCard(m);
        }
        else
        {
            if (m.Points.Count > 1)
            {
                var shape = new Polygon
                {
                    Fill = color,
                    IsHitTestVisible = false,
                    FillRule = FillRule.Nonzero,
                };
                foreach (var pt in Artwork.Outline(m, w, h))
                    shape.Points.Add(new(pt.X, pt.Y));
                Add(shape);
            }
            foreach (var cap in new[] { p, m.Points[^1] })
            {
                var r = Artwork.Radius(m, cap, w);
                var dot = new Ellipse
                {
                    Fill = color,
                    Width = 2 * r,
                    Height = 2 * r,
                    IsHitTestVisible = false,
                };
                Canvas.SetLeft(dot, cap.X * w - r);
                Canvas.SetTop(dot, cap.Y * h - r);
                Add(dot);
            }
        }
    }

    private Sample SampleOf(PointerPoint p) =>
        new(
            (float)Math.Clamp(p.Position.X / Frame.Width, 0, 1),
            (float)Math.Clamp(p.Position.Y / Frame.Height, 0, 1),
            p.PointerDeviceType == PointerDeviceType.Pen ? p.Properties.Pressure : .5f
        );

    private Mark? Hit(Point p) =>
        marks.LastOrDefault(m => cards.TryGetValue(m.Id, out var card)
            ? new Rect(Canvas.GetLeft(card), Canvas.GetTop(card), card.ActualWidth, card.ActualHeight).Contains(p)
            : Artwork.Hit(m, p.X, p.Y, Frame.Width, Frame.Height));

    private void EraseTap(Point p)
    {
        if (pointer == null && Hit(p) is { } hit)
            Commit([new(Number, hit, null)]);
    }

    internal static bool IsEraser(PointerPoint p) => p.PointerDeviceType == PointerDeviceType.Pen &&
        (p.Properties.IsEraser || p.Properties.IsInverted || p.Properties.IsBarrelButtonPressed);

    // Keep keyboard and automation button semantics. Pointer gestures belong to
    // the paper until a tap is confirmed, even when they begin over a link.
    private class PaperButton(SlidePage page) : Button
    {
        protected override void OnPointerPressed(PointerRoutedEventArgs e)
        {
            if (e.Pointer.PointerDeviceType != PointerDeviceType.Touch)
                page.Pressed(this, e);
        }

        protected override void OnTapped(TappedRoutedEventArgs e)
        {
            if (e.PointerDeviceType != PointerDeviceType.Touch || page.pointer != null) return;
            e.Handled = true;
            var position = e.GetPosition(page.Frame);
            if (page.workspace.Tool == "Eraser") page.EraseTap(position);
            else if (Flyout != null) Flyout.ShowAt(this);
            else if (page.workspace.Tool == "Text") page.PlaceText(position);
        }
    }

    private sealed class CardButton(SlidePage page) : Button
    {
        protected override void OnPointerPressed(PointerRoutedEventArgs e)
        {
            if (IsEraser(e.GetCurrentPoint(this))) page.Pressed(this, e);
            else base.OnPointerPressed(e);
        }
    }

    private void Pressed(object sender, PointerRoutedEventArgs e)
    {
        if (
            ink == null
            || pointer != null
            || e.Pointer.PointerDeviceType == PointerDeviceType.Touch
        )
            return;
        var p = e.GetCurrentPoint(ink);
        if (
            !(p.PointerDeviceType == PointerDeviceType.Pen && p.IsInContact)
            && !p.Properties.IsLeftButtonPressed
            && !IsEraser(p)
        )
            return;
        var erase = workspace.Tool == "Eraser" || IsEraser(p);
        if (workspace.TextPage is SlidePage editing)
        {
            editing.FinishText(true);
            e.Handled = true;
            if (!erase) return;
        }
        penContact = p.PointerDeviceType == PointerDeviceType.Pen;
        if (penContact)
            workspace.BeginPenContact();
        if (!ink.CapturePointer(e.Pointer))
        {
            EndPenContact();
            return;
        }
        pointer = e.Pointer.PointerId;
        ReaderTrace.Log.Contact(workspace.Id, Number);
        workspace.InkInput();
        e.Handled = true;
        erasing = erase;
        pressPosition = e.GetCurrentPoint(null).Position;
        placing = !erase && workspace.Tool == "Text";
        if (!erase && sender is Button { Flyout: { } menu } button)
            pendingTap = () => menu.ShowAt(button);
        else if (placing)
            pendingTap = () => PlaceText(p.Position);
        if (placing) return;
        if (!erasing && workspace.Tool == "Pan")
        {
            panPosition = e.GetCurrentPoint(null).Position;
            return;
        }
        if (erasing)
        {
            erased.Clear();
            Erase(p.Position);
            return;
        }
        strokeAnchor = CaptureAnchor();
        points = [SampleOf(p)];
        preview = new Canvas { IsHitTestVisible = false };
        ink.Children.Add(preview);
    }

    private void Erase(Point p)
    {
        var hit = Hit(p);
        if (hit == null)
            return;
        marks.Remove(hit);
        erased.Add(new(Number, hit, null));
        RemoveVisual(hit.Id);
    }

    private void Moved(object sender, PointerRoutedEventArgs e)
    {
        if (pointer != e.Pointer.PointerId || ink == null)
            return;
        var p = e.GetCurrentPoint(ink);
        e.Handled = true;
        workspace.InkInput();
        if (pendingTap != null)
        {
            // Measure in viewport pixels so zoom does not change drag sensitivity.
            foreach (var sample in e.GetIntermediatePoints(null))
            {
                var dx = sample.Position.X - pressPosition.X;
                var dy = sample.Position.Y - pressPosition.Y;
                if (dx * dx + dy * dy > 16) { pendingTap = null; break; }
            }
            if (pendingTap != null) return;
        }
        if (placing) return;
        if (panPosition is Point last)
        {
            var next = e.GetCurrentPoint(null).Position;
            workspace.Pan(last.X - next.X, last.Y - next.Y);
            panPosition = next;
            return;
        }
        int start = points.Count - 1;
        foreach (var q in e.GetIntermediatePoints(ink).Reverse())
        {
            if (erasing)
            {
                Erase(q.Position);
                continue;
            }
            var s = SampleOf(q);
            if (points.Count > 0 && s.X == points[^1].X && s.Y == points[^1].Y)
                continue;
            points.Add(s);
        }
        // Only outline the new batch of samples. Reuse the saved stroke's
        // pressure curve without rebuilding a long stroke on every pointer move.
        if (preview != null && points.Count > start + 1)
        {
            var mark = new Mark("", workspace.Color, workspace.Thickness, points.GetRange(start, points.Count - start));
            var segment = new Polygon { Fill = Brush(mark.Color), FillRule = FillRule.Nonzero };
            foreach (var pt in Artwork.Outline(mark, (float)Frame.Width, (float)Frame.Height))
                segment.Points.Add(new(pt.X, pt.Y));
            preview.Children.Add(segment);
        }
    }

    private void Lost(object sender, PointerRoutedEventArgs e)
    {
        if (pointer == e.Pointer.PointerId)
            Finish();
    }

    private void Released(object sender, PointerRoutedEventArgs e)
    {
        if (pointer != e.Pointer.PointerId)
            return;
        e.Handled = true;
        Moved(sender, e);
        var tap = pendingTap;
        Finish();
        ink?.ReleasePointerCapture(e.Pointer);
        tap?.Invoke();
    }

    private void EndPenContact()
    {
        if (!penContact) return;
        penContact = false;
        workspace.EndPenContact();
    }

    internal void FinishPointer()
    {
        if (pointer != null) Finish();
    }

    private void Finish()
    {
        ReaderTrace.Log.PenUp(workspace.Id, points.Count);
        pointer = null;
        workspace.PointerEnded();
        EndPenContact();
        placing = false;
        if (pendingTap != null) points.Clear();
        pendingTap = null;
        if (panPosition != null)
        {
            panPosition = null;
            return;
        }
        List<Edit> edits = [];
        if (erasing)
            edits.AddRange(erased);
        else if (points.Count > 0)
            edits.Add(
                new(Number, null, new(Mark.NewId(), workspace.Color, workspace.Thickness, points, Anchor: strokeAnchor))
            );
        erasing = false;
        erased.Clear();
        var finishedPreview = preview;
        preview = null;
        points = [];
        Commit(edits);
        if (finishedPreview != null)
            ink?.Children.Remove(finishedPreview);
    }

    private void Commit(List<Edit> edits)
    {
        if (edits.Count == 0)
            return;
        // Apply to the page immediately. Pin it until its last transaction
        // commits so virtualization cannot reload an older database snapshot.
        unsaved++;
        workspace.Host.Writes.Enqueue(db =>
        {
            ReaderTrace.Log.Saving(workspace.Id, Number);
            db.Change(workspace.Id, edits);
        }, () =>
        {
            ReaderTrace.Log.Saved(workspace.Id, Number);
            unsaved--;
        });
        if (ink != null)
            foreach (var edit in edits)
            {
                if (edit.Before != null)
                {
                    marks.RemoveAll(m => m.Id == edit.Before.Id);
                    RemoveVisual(edit.Before.Id);
                }
                if (edit.After != null)
                {
                    marks.Add(edit.After);
                    DrawMark(edit.After);
                }
            }
        RefreshTags(edits);
        workspace.MarkChanged(Number, marks.Count != 0);
        ReaderTrace.Log.Drawn(workspace.Id, Number);
    }
}
