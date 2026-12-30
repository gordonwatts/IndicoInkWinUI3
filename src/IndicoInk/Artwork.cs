using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using IndicoInk.Core;

namespace IndicoInk;

internal static class Artwork
{
    public static byte[] ExportPng(Bitmap? slide, List<Mark> marks, int width, List<string>? overflow = null)
    {
        // PDF render options use logical pixels. Use the decoded bitmap's aspect
        // ratio and map the entire source into the same pixel space as the marks.
        int height = slide == null ? 2200 : Math.Max(1, (int)Math.Round((double)width * slide.Height / slide.Width));
        var tags = NotebookTag.Groups(marks);
        int margin = tags.Count == 0 ? 0 : 120;
        using var image = new Bitmap(width + margin, height, PixelFormat.Format32bppArgb);
        image.SetResolution(96, 96);
        using (var g = Graphics.FromImage(image))
        {
            g.Clear(Color.White);
            if (slide != null)
            {
                g.PageUnit = GraphicsUnit.Pixel;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(slide, new Rectangle(0, 0, width, height),
                    0, 0, slide.Width, slide.Height, GraphicsUnit.Pixel);
            }
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            if (tags.Count > 0)
            {
                g.FillRectangle(Brushes.AliceBlue, 0, 0, margin, height);
                var step = Math.Min(48f, (float)height / tags.Count);
                using var font = new Font("Segoe UI", Math.Min(32, step * .7f), GraphicsUnit.Pixel);
                float next = 0;
                for (int i = 0; i < tags.Count; i++)
                {
                    var y = Math.Clamp(tags[i].Top * height, next, Math.Max(next, height - (tags.Count - i) * step));
                    g.DrawString(tags[i].Anchor.Slide.ToString(), font, Brushes.MidnightBlue, 6, y);
                    g.DrawLine(Pens.SteelBlue, margin - 22, y + step / 2, margin, tags[i].Top * height);
                    next = y + step;
                }
                g.TranslateTransform(margin, 0);
            }
            foreach (var mark in marks)
                Paint(g, mark, width, height, overflow);
        }
        using var result = new MemoryStream();
        image.Save(result, ImageFormat.Png);
        return result.ToArray();
    }

    // Stored widths are in pixels at a 1000-pixel page width. Points are fractions
    // of each page so the same geometry can be used for display and PNG export.
    public static float Radius(Mark m, Sample p, float width) =>
        Math.Max(.35f, m.Width * width / 2000 * (.4f + 1.2f * Math.Clamp(p.Pressure, 0, 1)));

    public static PointF[] Outline(Mark mark, float w, float h)
    {
        var pts = mark.Points;
        var polygon = new PointF[pts.Count * 2];
        for (int i = 0; i < pts.Count; i++)
        {
            var p = pts[i];
            var a = pts[Math.Max(i - 1, 0)];
            var b = pts[Math.Min(i + 1, pts.Count - 1)];
            var dx = (b.X - a.X) * w;
            var dy = (b.Y - a.Y) * h;
            var len = MathF.Sqrt(dx * dx + dy * dy);
            var radius = Radius(mark, p, w);
            var x = len > 0 ? -dy / len * radius : 0;
            var y = len > 0 ? dx / len * radius : radius;
            polygon[i] = new(p.X * w + x, p.Y * h + y);
            polygon[^(i + 1)] = new(p.X * w - x, p.Y * h - y);
        }
        return polygon;
    }

    public static Color NotePaper(Color ink)
    {
        // Keep neutral ink on traditional cream paper. Mix colored ink into white.
        if (ink.R == ink.G && ink.G == ink.B && ink.R < 64 || ink.ToArgb() == Color.FromArgb(32, 33, 36).ToArgb())
            return Color.FloralWhite;
        return Color.FromArgb((3 * 255 + ink.R) / 4, (3 * 255 + ink.G) / 4, (3 * 255 + ink.B) / 4);
    }

    public static string FullNotes(IEnumerable<string> notes)
    {
        var markdown = new System.Text.StringBuilder();
        foreach (var text in notes)
        {
            // Choose a fence that cannot be terminated by literal Markdown in the note.
            int run = 0, longest = 0;
            foreach (char c in text)
            {
                run = c == '`' ? run + 1 : 0;
                longest = Math.Max(longest, run);
            }
            string fence = new('`', Math.Max(3, longest + 1));
            markdown.Append("\n**Full note**\n\n").Append(fence).Append('\n')
                .Append(text).Append('\n').Append(fence).Append('\n');
        }
        return markdown.ToString();
    }

    public static void Paint(Graphics gfx, Mark m, int w, int h, List<string>? overflow = null)
    {
        if (m.Points.Count == 0)
            return;
        var p = m.Points[0];
        using var brush = new SolidBrush(ColorTranslator.FromHtml(m.Color));
        if (m.Text != null)
        {
            using var font = new Font("Segoe UI", Math.Max(8, .019f * w), GraphicsUnit.Pixel);
            using var format = StringFormat.GenericTypographic;
            var width = Math.Clamp(m.TextWidth * w, 1, w);
            var padding = Math.Min(8f, width / 5);
            var innerWidth = Math.Max(1, width - 2 * padding);
            var textSize = gfx.MeasureString(m.Text, font, (int)Math.Ceiling(innerWidth), format);
            var measured = (float)Math.Ceiling(textSize.Height) + 2 * padding;
            if (measured > h) overflow?.Add(m.Text);
            var height = Math.Min(h, measured);
            var x = Math.Clamp(p.X * w, 0, w - width);
            var y = Math.Clamp(p.Y * h, 0, h - height);
            using var backing = new SolidBrush(NotePaper(brush.Color));
            using var outline = new Pen(Color.DimGray, Math.Max(1, w / 800f));
            gfx.FillRectangle(backing, x, y, width, height);
            gfx.DrawRectangle(outline, x, y, width, height);
            gfx.DrawString(m.Text, font, Brushes.Black, new RectangleF(x + padding, y + padding,
                innerWidth, Math.Max(1, height - padding)), format);
        }
        else
        {
            gfx.SmoothingMode = SmoothingMode.AntiAlias;
            if (m.Points.Count > 1)
                gfx.FillPolygon(brush, Outline(m, w, h), FillMode.Winding);
            foreach (var cap in new[] { p, m.Points[^1] })
            {
                var r = Radius(m, cap, w);
                gfx.FillEllipse(brush, cap.X * w - r, cap.Y * h - r, r * 2, r * 2);
            }
        }
    }

    public static bool Hit(Mark m, double x, double y, double w, double h)
    {
        if (m.Points.Count == 0)
            return false;
        var p = m.Points[0];
        if (m.Text != null)
        {
            var lineHeight = .027 * w;
            var rows = m
                .Text.Split('\n')
                .Sum(line => Math.Max(1, Math.Ceiling(line.Length * .010 / m.TextWidth)));
            return x >= p.X * w
                && x <= (p.X + m.TextWidth) * w
                && y >= p.Y * h
                && y <= p.Y * h + rows * lineHeight;
        }
        for (int i = 0; i < m.Points.Count; i++)
        {
            var q = m.Points[i];
            var dx = (q.X - p.X) * w;
            var dy = (q.Y - p.Y) * h;
            var t =
                dx * dx + dy * dy > 0
                    ? Math.Clamp(
                        ((x - p.X * w) * dx + (y - p.Y * h) * dy) / (dx * dx + dy * dy),
                        0,
                        1
                    )
                    : 0;
            if (
                Math.Pow(x - p.X * w - dx * t, 2) + Math.Pow(y - p.Y * h - dy * t, 2)
                <= Math.Pow(8 + Radius(m, q, (float)w), 2)
            )
                return true;
            p = q;
        }
        return false;
    }
}
