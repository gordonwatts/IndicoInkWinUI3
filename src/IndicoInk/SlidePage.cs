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

internal sealed class SlidePage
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
    private List<Sample> points = [];
    private readonly List<Edit> erased = [];
    private Polyline? preview;
    private bool erasing;
    private Point? panPosition;
    private Mark? moving;
    private bool resizing;
    private Point dragOrigin;
    private Mark? dragged;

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
            ink.Tapped += Tapped;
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
            marks = workspace.Host.Db.Marks(workspace.Id, Number);
            Draw();
        }
    }

    internal void Release()
    {
        if (ink == null || pointer != null)
            return;
        ink.PointerPressed -= Pressed;
        ink.PointerMoved -= Moved;
        ink.PointerReleased -= Released;
        ink.PointerCaptureLost -= Lost;
        ink.PointerCanceled -= Lost;
        ink.Tapped -= Tapped;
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
            var text = new TextBlock
            {
                Text = m.Text,
                FontSize = Math.Max(8, .019 * w),
                Foreground = color,
                Width = m.TextWidth * w,
                TextWrapping = TextWrapping.Wrap,
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(text, p.X * w);
            Canvas.SetTop(text, p.Y * h);
            Add(text);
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
            !p.Properties.IsLeftButtonPressed
            && !p.Properties.IsEraser
            && !p.Properties.IsBarrelButtonPressed
        )
            return;
        erasing =
            workspace.Tool == "Eraser"
            || p.Properties.IsEraser
            || p.Properties.IsInverted
            || p.Properties.IsBarrelButtonPressed;
        if (!erasing && workspace.Tool == "Pan")
        {
            panPosition = e.GetCurrentPoint(null).Position;
            pointer = e.Pointer.PointerId;
            ink.CapturePointer(e.Pointer);
            e.Handled = true;
            return;
        }
        if (!erasing && workspace.Tool == "Text")
        {
            moving = Hit(p.Position);
            if (moving?.Text == null)
            {
                moving = null;
                return;
            }
            dragOrigin = p.Position;
            dragged = null;
            resizing = p.Position.X > (moving.Points[0].X + moving.TextWidth) * Frame.Width - 16;
        }
        pointer = e.Pointer.PointerId;
        ink.CapturePointer(e.Pointer);
        e.Handled = true;
        if (erasing)
        {
            erased.Clear();
            Erase(p.Position);
            return;
        }
        if (moving != null)
            return;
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
        if (moving != null)
        {
            var dx = p.Position.X - dragOrigin.X;
            var dy = p.Position.Y - dragOrigin.Y;
            if (Math.Abs(dx) + Math.Abs(dy) < 4 && dragged == null)
                return;
            var a = moving.Points[0];
            dragged = resizing
                ? moving with
                {
                    TextWidth = (float)
                        Math.Clamp(
                            moving.TextWidth + dx / Frame.Width,
                            .06,
                            Math.Max(.06, 1 - a.X)
                        ),
                }
                : moving with
                {
                    Points =
                    [
                        new(
                            (float)Math.Clamp(a.X + dx / Frame.Width, 0, 1 - moving.TextWidth),
                            (float)Math.Clamp(a.Y + dy / Frame.Height, 0, .98)
                        ),
                    ],
                };
            RemoveVisual(moving.Id);
            DrawMark(dragged);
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

    private void Finish()
    {
        pointer = null;
        if (panPosition != null)
        {
            panPosition = null;
            return;
        }
        List<Edit> edits = [];
        if (erasing)
            edits.AddRange(erased);
        else if (moving != null && dragged != null)
            edits.Add(new(Number, moving, dragged));
        else if (moving != null)
        {
            var m = moving;
            workspace.Host.Run(_ => EditText(m, m.Points[0]));
        }
        else if (points.Count > 0)
            edits.Add(
                new(Number, null, new(Mark.NewId(), workspace.Color, workspace.Thickness, points))
            );
        erasing = false;
        erased.Clear();
        if (preview != null)
            ink?.Children.Remove(preview);
        preview = null;
        moving = null;
        dragged = null;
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

    private void Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (ink == null || pointer != null)
            return;
        if (workspace.Tool != "Text")
            return;
        var p = e.GetPosition(ink);
        var m = Hit(p);
        if (m?.Text == null)
            m = null;
        // Mouse and pen taps on an existing note are handled by the drag gesture.
        if (m != null && e.PointerDeviceType != PointerDeviceType.Touch)
            return;
        var at = new Sample(
            (float)Math.Clamp(p.X / Frame.Width, 0, .93),
            (float)Math.Clamp(p.Y / Frame.Height, 0, .97)
        );
        workspace.Host.Run(_ => EditText(m, at));
        e.Handled = true;
    }

    internal Task AddText() => EditText(null, new Sample(.33f, .33f));

    private async Task EditText(Mark? original, Sample at)
    {
        var box = new TextBox
        {
            Header = "Text",
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinWidth = 260,
            Text = original?.Text ?? "",
            MaxHeight = 300,
        };
        var width = new NumberBox
        {
            Header = "Width (% of page)",
            Minimum = 6,
            Maximum = 100,
            Value = (original?.TextWidth ?? .32) * 100,
        };
        var panel = MainWindow.Column(
            box,
            width,
            MainWindow.Label(
                "Enter saves. Shift+Enter adds a line. Clear the text to delete the note."
            )
        );
        if (
            !await workspace.Host.Dialog(
                original == null ? "Add text note" : "Edit text note",
                panel,
                "Save",
                noteEditor: box
            )
        )
            return;
        if (string.IsNullOrWhiteSpace(box.Text))
        {
            if (original != null)
                Commit([new(Number, original, null)]);
            return;
        }
        var size = (float)(double.IsFinite(width.Value) ? width.Value / 100 : .32);
        var p = original?.Points[0] ?? at;
        var next = new Mark(
            original?.Id ?? Mark.NewId(),
            original?.Color ?? workspace.Color,
            1,
            [p with { X = Math.Min(p.X, 1 - size) }],
            box.Text,
            size
        );
        Commit([new(Number, original, next)]);
    }
}
