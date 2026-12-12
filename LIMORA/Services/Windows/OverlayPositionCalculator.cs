using System.Drawing;
using LIMORA.Models;

namespace LIMORA.Services.Windows;

public static class OverlayPositionCalculator
{
    public static string ProfileKey(string monitor, Size size, uint dpi) =>
        $"{monitor}/{size.Width}x{size.Height}@{dpi}";

    public static Point Calculate(Rectangle window, Size overlay, uint dpi, AppSettings settings, Rectangle? composer = null)
    {
        var scale = Math.Max(1, dpi) / 96d;
        int x;
        int y;
        if (settings.AutomaticPosition && composer is { } found)
        {
            var minX = window.Left + Math.Min(12, Math.Max(0, (window.Width - overlay.Width) / 2));
            var maxX = Math.Max(minX, window.Right - overlay.Width - 12);
            x = Math.Clamp(found.Right + 8, minX, maxX);
            y = found.Top + (found.Height - overlay.Height) / 2;
        }
        else
        {
            var anchor = CalculateAnchorPosition(window, overlay, settings.Anchor, composer);
            x = anchor.X;
            x += (int)Math.Round(settings.OffsetX * scale);
            y = anchor.Y + (int)Math.Round(settings.OffsetY * scale);
        }

        x = Math.Clamp(x, window.Left + 4, Math.Max(window.Left + 4, window.Right - overlay.Width - 4));
        y = Math.Clamp(y, window.Top + 4, Math.Max(window.Top + 4, window.Bottom - overlay.Height - 4));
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
