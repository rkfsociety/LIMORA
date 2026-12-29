using System.Drawing;
using LIMORA.Models;

namespace LIMORA.Services.Windows;

public static class OverlayPositionCalculator
{
    public static string ProfileKey(string monitor, Size size, uint dpi) =>
        $"{monitor}/{size.Width}x{size.Height}@{dpi}";

    public static Point Calculate(Rectangle window, Size overlay, uint dpi, AppSettings settings, Rectangle? composer = null, Rectangle? clampBounds = null)
    {
        var scale = Math.Max(1, dpi) / 96d;
        int x;
        int y;
        if (settings.AutomaticPosition && composer is { } found)
        {
            var gap = Math.Max(1, (int)Math.Round(8 * scale));
            y = found.Top + (found.Height - overlay.Height) / 2;
            if (found.Right + gap + overlay.Width <= window.Right - 4)
                x = found.Right + gap;
            else if (found.Left - gap - overlay.Width >= window.Left + 4)
                x = found.Left - gap - overlay.Width;
            else
            {
                x = found.Right - overlay.Width;
                y = found.Top - gap - overlay.Height;
                if (y < window.Top + 4 && found.Bottom + gap + overlay.Height <= window.Bottom - 4)
                    y = found.Bottom + gap;
            }
        }
        else
        {
            var anchor = CalculateAnchorPosition(window, overlay, settings.Anchor);
            x = anchor.X;
            x += (int)Math.Round(settings.OffsetX * scale);
            y = anchor.Y + (int)Math.Round(settings.OffsetY * scale);
        }

        var bounds = settings.AutomaticPosition ? window : clampBounds;
        if (bounds is { } area)
        {
            x = Math.Clamp(x, area.Left + 4, Math.Max(area.Left + 4, area.Right - overlay.Width - 4));
            y = Math.Clamp(y, area.Top + 4, Math.Max(area.Top + 4, area.Bottom - overlay.Height - 4));
        }
        return new Point(x, y);
    }

    public static Point CalculateAnchorPosition(Rectangle window, Size overlay, OverlayAnchor anchor, Rectangle? composer = null)
    {
        if (composer is { } found)
        {
            var relativeX = anchor == OverlayAnchor.BottomLeft
                ? found.Left - overlay.Width - 8
                : found.Right + 8;
            var relativeY = found.Top + (found.Height - overlay.Height) / 2;
            return new Point(relativeX, relativeY);
        }

        var x = anchor switch
        {
            OverlayAnchor.BottomLeft => window.Left + 18,
            OverlayAnchor.BottomRight => window.Right - overlay.Width - 18,
            _ => window.Left + (window.Width - overlay.Width) / 2
        };
        var y = window.Bottom - overlay.Height;
        return new Point(x, y);
    }
}
