using System.Drawing;
using System.Drawing.Drawing2D;
using UnityTimeTracker.Services;

namespace UnityTimeTracker.Tray;

public static class TrayIconGenerator
{
    public static Icon GenerateTrayIcon(bool isTracking, bool isPaused)
    {
        const int size = 32;
        using var bitmap = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);

            Color obsidian = Color.FromArgb(17, 17, 16);     // #111110
            Color surface = Color.FromArgb(27, 27, 24);      // #1b1b18
            Color hairline = Color.FromArgb(46, 45, 41);
            Color copper = Color.FromArgb(222, 146, 89);     // #de9259
            Color ivory = Color.FromArgb(239, 237, 231);     // #efede7
            Color sage = Color.FromArgb(107, 196, 150);      // #6bc496
            Color ochre = Color.FromArgb(224, 176, 89);      // #e0b059
            Color stone = Color.FromArgb(111, 107, 99);      // #6f6b63

            Color ringColor;
            Color dotColor;
            if (isPaused)
            {
                ringColor = ochre;
                dotColor = ochre;
            }
            else if (isTracking)
            {
                ringColor = copper;
                dotColor = sage;
            }
            else
            {
                ringColor = copper;
                dotColor = stone;
            }

            var badgeRect = new RectangleF(1.5f, 1.5f, 29f, 29f);
            using (var path = GetRoundedRectanglePath(badgeRect, 8f))
            {
                using var brush = new LinearGradientBrush(badgeRect, surface, obsidian, 45f);
                g.FillPath(brush, path);

                using var borderPen = new Pen(isTracking ? copper : hairline, 1.4f);
                g.DrawPath(borderPen, path);
            }

            using (var ringPen = new Pen(ringColor, 2.2f))
            {
                g.DrawEllipse(ringPen, 7.5f, 7.5f, 17f, 17f);
            }

            using (var handPen = new Pen(ivory, 2.1f)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round
            })
            {
                g.DrawLine(handPen, 16f, 16f, 16f, 11f);
                g.DrawLine(handPen, 16f, 16f, 20f, 18.5f);
            }

            var dotRect = new RectangleF(21f, 21f, 8.5f, 8.5f);
            using (var dotBrush = new SolidBrush(dotColor))
            {
                g.FillEllipse(dotBrush, dotRect);
            }
            using (var dotBorderPen = new Pen(obsidian, 1.6f))
            {
                g.DrawEllipse(dotBorderPen, dotRect);
            }
        }

        IntPtr hIcon = bitmap.GetHicon();
        var icon = (Icon)Icon.FromHandle(hIcon).Clone();
        Win32Helper.DestroyIcon(hIcon);
        return icon;
    }

    private static GraphicsPath GetRoundedRectanglePath(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        float diameter = radius * 2;
        var arc = new RectangleF(rect.X, rect.Y, diameter, diameter);

        path.AddArc(arc, 180, 90);
        arc.X = rect.Right - diameter;
        path.AddArc(arc, 270, 90);
        arc.Y = rect.Bottom - diameter;
        path.AddArc(arc, 0, 90);
        arc.X = rect.Left;
        path.AddArc(arc, 90, 90);
        path.CloseFigure();
        return path;
    }
}
