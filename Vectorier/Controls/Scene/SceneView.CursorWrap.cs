using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Vectorier.Services;

namespace Vectorier.Controls.Scene;

public partial class SceneView
{
    private Vector _dragWrapOffset;

    private Point DragPoint(Point pointer) => pointer + _dragWrapOffset;

    private Point WrapTransformPointer(Point pointer)
    {
        var dragPoint = DragPoint(pointer);
        if (TryWrapPointer(pointer))
            _dragWrapOffset += (Vector)(pointer - _lastPointer);
        return dragPoint;
    }

    private bool TryWrapPointer(Point pointer)
    {
        var platform = AppServices.Platform;
        if (platform?.CanRepositionPointer != true || TopLevel.GetTopLevel(this)?.Screens is not { } screens)
            return false;

        var screenPoint = this.PointToScreen(pointer);
        var screen = screens.ScreenFromPoint(screenPoint) ?? screens.ScreenFromVisual(this);
        if (screen == null)
            return false;

        var topLeft = this.PointToScreen(default);
        var bottomRight = this.PointToScreen(new Point(Bounds.Width, Bounds.Height));
        var area = new PixelRect(topLeft, bottomRight).Intersect(screen.Bounds);
        if (area.Width <= 0 || area.Height <= 0)
            return false;

        var target = new PixelPoint(
            WrapCoordinate(screenPoint.X, area.X, area.Right),
            WrapCoordinate(screenPoint.Y, area.Y, area.Bottom));

        if (target == screenPoint || !platform.TryRepositionPointer(target))
            return false;

        // Treat the next mouse event at the new position as zero motion.
        _lastPointer = this.PointToClient(target);
        return true;
    }

    private static int WrapCoordinate(int coordinate, int start, int end)
    {
        const int edge = 3;
        const int inset = 10;
        if (end - start <= inset * 2)
            return coordinate;
        if (coordinate <= start + edge)
            return end - inset;
        if (coordinate >= end - edge - 1)
            return start + inset;
        return coordinate;
    }
}
