using System.Drawing;
using System.Drawing.Drawing2D;
using IndicoInk.Core;

namespace IndicoInk;

internal static class Artwork
{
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

    public static void Paint(Graphics gfx, Mark m, int w, int h)
    {
        if (m.Points.Count == 0)
            return;
        var p = m.Points[0];
        using var brush = new SolidBrush(ColorTranslator.FromHtml(m.Color));
        if (m.Text != null)
        {
            using var font = new Font("Segoe UI", Math.Max(8, .019f * w), GraphicsUnit.Pixel);
            gfx.DrawString(
                m.Text,
                font,
                brush,
                new RectangleF(p.X * w, p.Y * h, m.TextWidth * w, h - p.Y * h),
                StringFormat.GenericTypographic
            );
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
