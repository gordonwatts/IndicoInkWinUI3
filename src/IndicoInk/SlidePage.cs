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
    internal bool HasPointer => pointer.HasValue;
    private bool penContact;
    private List<Sample> points = [];
    private readonly List<Edit> erased = [];
    private Polyline? preview;
    private bool erasing;
    private Point? panPosition;
    internal SlidePage(Workspace w, int n, double ratio)
    {
        workspace = w;
        Number = n;
        this.ratio = ratio;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(Frame, "Slide " + n);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(Frame, "SlidePage" + n);
    }

    internal void Size(double width)
    {
        if (Math.Abs(Frame.Width - width) < .5)
            return;
        Frame.Width = width;
        Frame.Height = width * ratio;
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
            hotspots = new Canvas();
            foreach (var link in workspace.LinksOn(Number))
            {
                var button = MainWindow.Named(new Button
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
                button.RightTapped += (_, e) => { button.Flyout.ShowAt(button); e.Handled = true; };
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
            marks = workspace.Host.Db.Marks(workspace.Id, Number);
            Draw();
        }
    }

    internal void Release()
    {
        if (ink == null || pointer != null || activeNote != null || cards.Values.Any(c => c.Dragging))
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
        marks.LastOrDefault(m => Artwork.Hit(m, p.X, p.Y, Frame.Width, Frame.Height));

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
            && !p.Properties.IsEraser
            && !p.Properties.IsBarrelButtonPressed
        )
            return;
        if (workspace.TextPage is SlidePage editing)
        {
            editing.FinishText(true);
            e.Handled = true;
            return;
        }
        if (workspace.Tool == "Text")
        {
            PlaceText(p.Position);
            e.Handled = true;
            return;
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
        e.Handled = true;
        erasing =
            workspace.Tool == "Eraser"
            || p.Properties.IsEraser
            || p.Properties.IsInverted
            || p.Properties.IsBarrelButtonPressed;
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
        points = [SampleOf(p)];
        preview = new Polyline
        {
            Stroke = Brush(workspace.Color),
            StrokeThickness = Math.Max(1, workspace.Thickness * Frame.Width / 1000),
            StrokeLineJoin = PenLineJoin.Round,
            IsHitTestVisible = false,
        };
        preview.Points.Add(p.Position);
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
        if (panPosition is Point last)
        {
            var next = e.GetCurrentPoint(null).Position;
            workspace.Pan(last.X - next.X, last.Y - next.Y);
            panPosition = next;
            return;
        }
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
            preview?.Points.Add(q.Position);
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
        Finish();
        ink?.ReleasePointerCapture(e.Pointer);
    }

    private void EndPenContact()
    {
        if (!penContact) return;
        penContact = false;
        workspace.EndPenContact();
    }

    private void Finish()
    {
        pointer = null;
        workspace.PointerEnded();
        EndPenContact();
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
                new(Number, null, new(Mark.NewId(), workspace.Color, workspace.Thickness, points))
            );
        erasing = false;
        erased.Clear();
        if (preview != null)
            ink?.Children.Remove(preview);
        preview = null;
        points = [];
        Commit(edits);
    }

    private void Commit(List<Edit> edits)
    {
        if (edits.Count == 0)
            return;
        try
        {
            workspace.Host.Db.Change(workspace.Id, edits);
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
            workspace.MarkChanged(Number);
        }
        catch (Exception e)
        {
            Reload();
            workspace.Host.Report("Could not save this edit. " + e.Message);
        }
    }
}
