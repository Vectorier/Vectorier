using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Vectorier.Models.Scene;

namespace Vectorier.Controls.Scene;

public partial class SceneRenderer
{
    /// <summary>Topmost item under a screen point (overlays first, then the nearest layer).</summary>
    public RenderItem? HitTest(SceneViewport viewport, Point screen)
    {
        if (_needsRebuild)
            Rebuild();
        ProcessDirty();

        RenderItem? best = null;
        var candidates = new List<RenderItem>();
        int stamp = ++_stamp;
        foreach (var group in _groups)
        {
            var p = viewport.ScreenToLevel(screen, group);
            double tolerance = 3 / (viewport.Zoom * group.FrameScale);
            group.Grid.Query(new Rect(p.X - tolerance, p.Y - tolerance, tolerance * 2, tolerance * 2), stamp, candidates);
        }

        foreach (var item in candidates)
        {
            if (IsHidden(item) || IsLocked(item))
                continue;
            var p = viewport.ScreenToLevel(screen, item.Group);
            double tolerance = 3 / (viewport.Zoom * item.Group.FrameScale);
            if (!Contains(item, p, tolerance))
                continue;
            if (best == null || PickAbove(item, best))
                best = item;
        }
        return best;
    }

    /// <summary>Every element under a screen point (deepest owners), topmost first, without duplicates.</summary>
    public List<SceneElement> HitTestAll(SceneViewport viewport, Point screen)
    {
        if (_needsRebuild)
            Rebuild();
        ProcessDirty();
        var candidates = new List<RenderItem>();
        int stamp = ++_stamp;
        foreach (var group in _groups)
        {
            var p = viewport.ScreenToLevel(screen, group);
            double tolerance = 3 / (viewport.Zoom * group.FrameScale);
            group.Grid.Query(new Rect(p.X - tolerance, p.Y - tolerance, tolerance * 2, tolerance * 2), stamp, candidates);
        }
        var hits = new List<RenderItem>();
        foreach (var item in candidates)
        {
            if (IsHidden(item) || IsLocked(item))
                continue;
            var p = viewport.ScreenToLevel(screen, item.Group);
            double tolerance = 3 / (viewport.Zoom * item.Group.FrameScale);
            if (Contains(item, p, tolerance))
                hits.Add(item);
        }
        hits.Sort((a, b) => PickAbove(a, b) ? -1 : PickAbove(b, a) ? 1 : 0);
        var result = new List<SceneElement>();
        foreach (var item in hits)
            if (!result.Contains(item.Owner))
                result.Add(item.Owner);
        return result;
    }

    /// <summary>
    /// Picking priority (what a click selects first): gameplay elements by type (Comment, Item, Camera, Spawn,
    /// Trigger, Area, Platform, Trapezoid), then visuals by layer (front first), order in layer, type (Image,
    /// Animation, Particle, Object) and finally drawing order.
    /// </summary>
    private static bool PickAbove(RenderItem a, RenderItem b)
    {
        int pa = PickPriority(a), pb = PickPriority(b);
        bool gameplayA = pa < 9, gameplayB = pb < 9;
        if (gameplayA != gameplayB)
            return gameplayA;
        if (gameplayA)
            return pa != pb ? pa < pb : a.SortKey > b.SortKey;
        if (a.Group.Index != b.Group.Index)
            return a.Group.Index > b.Group.Index;
        int oa = a.Owner.Root.Order, ob = b.Owner.Root.Order;
        if (oa != ob)
            return oa > ob;
        if (pa != pb)
            return pa < pb;
        return a.SortKey > b.SortKey;
    }

    private static int PickPriority(RenderItem item)
    {
        // Content of a referenced Object selects the Object: it ranks as an Object.
        var type = item.Owner is ObjectElement ? ElementType.Object : item.Element.Type;
        return type switch
        {
            ElementType.BuildingIn or ElementType.BuildingOut => 0,
            ElementType.Comment => 1,
            ElementType.Item => 2,
            ElementType.Camera => 3,
            ElementType.Spawn => 4,
            ElementType.Trigger => 5,
            ElementType.Area => 6,
            ElementType.Platform => 7,
            ElementType.Trapezoid => 8,
            ElementType.Image => 9,
            ElementType.Animation => 10,
            ElementType.Particle => 11,
            ElementType.Model => 11,
            ElementType.Object => 12,
            _ => 13,
        };
    }

    private static bool Contains(RenderItem item, Point p, double tolerance)
    {
        var e = item.Element;
        var o = Origin(item);
        var local = new Point(p.X - o.X, p.Y - o.Y);
        Point[] corners = e is PointElement pe ? pe.GetLocalCorners() : e.GetLocalCorners();
        if (e is ModelElement { SilhouetteBounds: { } sb } model)
            corners = new[] { new Point(model.X + sb.Left, model.Y + sb.Top), new Point(model.X + sb.Right, model.Y + sb.Top), new Point(model.X + sb.Right, model.Y + sb.Bottom), new Point(model.X + sb.Left, model.Y + sb.Bottom) };
        return PointInPolygon(corners, local, tolerance);
    }

    private static bool PointInPolygon(Point[] poly, Point p, double tolerance)
    {
        double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
        foreach (var c in poly)
        {
            if (c.X < minX) minX = c.X;
            if (c.X > maxX) maxX = c.X;
            if (c.Y < minY) minY = c.Y;
            if (c.Y > maxY) maxY = c.Y;
        }
        minX -= tolerance; maxX += tolerance; minY -= tolerance; maxY += tolerance;
        if (p.X < minX || p.X > maxX || p.Y < minY || p.Y > maxY)
            return false;
        // Degenerate shapes (lines/points) are picked by their bounds.
        if (maxX - minX <= tolerance * 2.5 || maxY - minY <= tolerance * 2.5)
            return true;

        bool inside = false;
        for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++)
        {
            if ((poly[i].Y > p.Y) != (poly[j].Y > p.Y) &&
                p.X < (poly[j].X - poly[i].X) * (p.Y - poly[i].Y) / (poly[j].Y - poly[i].Y) + poly[i].X)
                inside = !inside;
        }
        return inside;
    }

    /// <summary>Editable owners on the gameplay layer whose drawn shapes overlap a screen rectangle.</summary>
    public async Task<List<SceneElement>> QueryRectAsync(SceneViewport viewport, Rect screenRect, CancellationToken cancellationToken)
    {
        if (_needsRebuild)
            Rebuild();
        ProcessDirty();

        var result = new List<SceneElement>();
        var seen = new HashSet<SceneElement>(ReferenceEqualityComparer.Instance);
        var candidates = new List<RenderItem>();
        int stamp = ++_stamp;
        foreach (var group in _groups)
        {
            if (group.Factor != GameplayFactor)
                continue;

            var a = viewport.ScreenToLevel(screenRect.TopLeft, group);
            var b = viewport.ScreenToLevel(screenRect.BottomRight, group);
            group.Grid.Query(RectEx.Box(a, b), stamp, candidates);
        }

        double seconds = AnimationClock.Seconds;
        foreach (var item in candidates)
        {
            if (cancellationToken.IsCancellationRequested)
                break;
            if (seen.Contains(item.Owner) || IsHidden(item) || IsLocked(item))
                continue;

            if (await OverlapsMarqueeAsync(item, viewport, screenRect, seconds, cancellationToken) &&
                !IsHidden(item) && !IsLocked(item) && seen.Add(item.Owner))
                result.Add(item.Owner);
        }
        return result;
    }

    private async Task<bool> OverlapsMarqueeAsync(RenderItem item, SceneViewport viewport, Rect screen, double seconds,
        CancellationToken cancellationToken)
    {
        var element = item.Element;
        var corners = ItemScreenCorners(viewport, item);
        if (!MarqueeOverlaps(corners, screen))
            return false;

        if (element is not (ImageElement or AnimationElement or ParticleElement))
            return true;

        if (element.SupportsColor && item.SpriteColor.A == 0)
            return false;

        var textures = _editor.Context.Textures;
        var entry = textures.Find(element.Name);
        if (entry == null)
            return textures.IsMissing(element.Name); // The visible missing-texture marker.

        var asset = await textures.GetAsync(entry.Name);
        if (asset == null || cancellationToken.IsCancellationRequested)
            return false;

        var origin = Origin(item);
        var (a, b, c, d) = element is ImageElement image
            ? image.GetBasis()
            : (element.Width, 0d, 0d, element.Height);
        var unitToScreen = new Matrix(a, b, c, d, origin.X + element.X, origin.Y + element.Y) *
            viewport.LevelToScreen(item.Group);
        var (source, box, rotated) = asset.FramePlacement(new Rect(0, 0, 1, 1), asset.FrameAt(seconds));
        if (source.Width <= 0 || source.Height <= 0)
            return false;

        var pixelsToUnit = Matrix.CreateTranslation(-source.X, -source.Y);
        if (rotated)
        {
            pixelsToUnit *= Matrix.CreateScale(box.Height / source.Width, box.Width / source.Height) *
                Matrix.CreateRotation(-Math.PI / 2) * Matrix.CreateTranslation(box.X, box.Bottom);
        }
        else
        {
            pixelsToUnit *= Matrix.CreateScale(box.Width / source.Width, box.Height / source.Height) *
                Matrix.CreateTranslation(box.X, box.Y);
        }

        var pixelsToScreen = pixelsToUnit * unitToScreen;
        if (!pixelsToScreen.HasInverse)
            return false;

        var toPixels = pixelsToScreen.Invert();
        Point[] marquee = [screen.TopLeft.Transform(toPixels), screen.TopRight.Transform(toPixels),
            screen.BottomRight.Transform(toPixels), screen.BottomLeft.Transform(toPixels)];
        return MarqueeAlphaMask.Overlaps(asset.Bitmap, source, marquee);
    }

    internal static bool MarqueeOverlaps(ReadOnlySpan<Point> polygon, Rect box)
    {
        if (!PolygonBounds(polygon).Intersects(box))
            return false;

        var center = box.Center;
        for (int i = 0; i < polygon.Length; i++)
        {
            var edge = polygon[(i + 1) % polygon.Length] - polygon[i];
            if (edge.X == 0 && edge.Y == 0)
                continue;

            double nx = -edge.Y, ny = edge.X;
            double min = double.PositiveInfinity, max = double.NegativeInfinity;
            foreach (var point in polygon)
            {
                var projection = (point.X - center.X) * nx + (point.Y - center.Y) * ny;
                min = Math.Min(min, projection);
                max = Math.Max(max, projection);
            }
            double radius = (Math.Abs(nx) * box.Width + Math.Abs(ny) * box.Height) / 2;
            if (min >= radius || max <= -radius)
                return false;
        }
        return true;
    }

    internal static Rect PolygonBounds(ReadOnlySpan<Point> polygon)
    {
        double left = double.PositiveInfinity, top = double.PositiveInfinity;
        double right = double.NegativeInfinity, bottom = double.NegativeInfinity;
        foreach (var point in polygon)
        {
            left = Math.Min(left, point.X);
            top = Math.Min(top, point.Y);
            right = Math.Max(right, point.X);
            bottom = Math.Max(bottom, point.Y);
        }
        return new Rect(left, top, right - left, bottom - top);
    }
}
