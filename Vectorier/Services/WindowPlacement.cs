using System;
using Avalonia;
using Avalonia.Controls;

namespace Vectorier.Services;

internal static class WindowPlacement
{
    public static void Apply(Window window, Window? previous, bool scaleToDisplay)
    {
        var monitor = (previous == null ? null : previous.Screens.ScreenFromWindow(previous))
            ?? window.Screens.Primary;
        if (monitor == null) return;

        double dpi = monitor.Scaling;
        var area = monitor.WorkingArea;
        if (dpi <= 0 || area.Width <= 0 || area.Height <= 0) return;

        // Leave room for the title bar and resize borders before the native frame is shown.
        var frame = new Size(16, 48);
        if (window.FrameSize is { } outer)
            frame = new Size(Math.Max(frame.Width, outer.Width - window.ClientSize.Width),
                Math.Max(frame.Height, outer.Height - window.ClientSize.Height));

        var available = new Size(Math.Max(1, Math.Floor(area.Width / dpi - frame.Width)),
            Math.Max(1, Math.Floor(area.Height / dpi - frame.Height)));
        window.MinWidth = Math.Min(window.MinWidth, available.Width);
        window.MinHeight = Math.Min(window.MinHeight, available.Height);
        if (window.SizeToContent != SizeToContent.Manual)
        {
            window.MaxWidth = Math.Min(window.MaxWidth, available.Width);
            window.MaxHeight = Math.Min(window.MaxHeight, available.Height);
            return;
        }

        // Preferred sizes are in logical units at 1920 x 1080 and 100% scaling.
        double ratio = scaleToDisplay
            ? Math.Min(monitor.Bounds.Width / 1920d, monitor.Bounds.Height / 1080d) / dpi
            : 1;
        window.Width = Math.Clamp(Math.Round(window.Width * ratio), window.MinWidth, available.Width);
        window.Height = Math.Clamp(Math.Round(window.Height * ratio), window.MinHeight, available.Height);

        var center = area.Center;
        if (previous is { WindowState: WindowState.Normal })
        {
            var size = previous.FrameSize ?? previous.ClientSize;
            center = previous.Position + new PixelPoint((int)(size.Width * previous.RenderScaling / 2),
                (int)(size.Height * previous.RenderScaling / 2));
        }

        int width = (int)Math.Ceiling((window.Width + frame.Width) * dpi);
        int height = (int)Math.Ceiling((window.Height + frame.Height) * dpi);
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Position = new PixelPoint(
            Math.Clamp(center.X - width / 2, area.X, Math.Max(area.X, area.Right - width)),
            Math.Clamp(center.Y - height / 2, area.Y, Math.Max(area.Y, area.Bottom - height)));
    }
}
