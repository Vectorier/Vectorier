using Avalonia;
using Avalonia.Media;
using Vectorier.Models.Scene;
using Vectorier.Services;

namespace Vectorier.Controls.Scene;

internal static class MovesPlatformRenderer
{
    public static void DrawBackground(DrawingContext context, Size size) =>
        context.FillRectangle(SceneView.CanvasBackground, new Rect(size));

    public static Rect Draw(DrawingContext context, SceneElement platform, Point origin, double scale, bool selected = false)
    {
        var matrix = new Matrix(scale, 0, 0, scale, origin.X, origin.Y);
        return SceneRenderer.DrawMovePlatform(context, platform, matrix, selected);
    }
}

public partial class SceneView
{
    internal static IBrush CanvasBackground => Background;
}

public partial class SceneRenderer
{
    private static readonly IBrush BoundPlatformFill = Brush.Parse("#1700D2FF");
    private static readonly Pen BoundPlatformOutline = new(Brush.Parse("#00D2FF"), 3);

    internal static void DrawBoundPlatform(DrawingContext context, Point[] corners) =>
        DrawPolygon(context, BoundPlatformFill, BoundPlatformOutline, corners);

    // The moves preview has no level document, but its platforms use the same collision overlay.
    internal static Rect DrawMovePlatform(DrawingContext context, SceneElement platform, Matrix matrix, bool selected)
    {
        var bounds = ScreenRect(platform, platform.ParentWorldPosition, matrix);
        if (platform is TrapezoidElement slope)
        {
            var points = ToScreen(slope.GetLocalCorners(), slope.ParentWorldPosition, matrix);
            DrawPolygon(context, CollisionFill, selected ? SelectionPen : EditorPreferences.ShowPlatformOutline ? CollisionOutline : null, points);
            return bounds;
        }
        if (platform is AreaElement) DrawBox(context, bounds, AreaFill, EditorPreferences.ShowOutline ? AreaOutline : null);
        else DrawBox(context, bounds, CollisionFill, EditorPreferences.ShowPlatformOutline ? CollisionOutline : null);
        if (selected)
        {
            if (bounds.Width < 4 && bounds.Height < 4)
                context.DrawEllipse(null, SelectionPen, bounds.Center, 5, 5);
            else
                context.DrawRectangle(null, SelectionPen, bounds);
        }
        return bounds;
    }
}
