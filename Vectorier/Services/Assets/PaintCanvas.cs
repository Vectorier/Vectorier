using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Vectorier.Services.Assets;

public enum BrushKind
{
    Hard,
    Soft,
    Airbrush,
    /// <summary>Softens what is already painted (soft edge); color, blending and Erase do not apply.</summary>
    Blur,
    // Shape tools: the shape drawn in the Scene is filled with the color (or erased).
    Rectangle,
    Circle,
    Lasso,
    Polyline,
}

public static class BrushKindExtensions
{
    /// <summary>Fills a drawn shape instead of painting strokes.</summary>
    public static bool IsShape(this BrushKind kind) => kind >= BrushKind.Rectangle;
}

public enum PaintBlendMode
{
    Normal,
    Multiply,
    Screen,
    Overlay,
    Darken,
    Lighten,
    Add,
    Erase,
}

/// <summary>Brush settings for one stroke.</summary>
public readonly record struct BrushSettings(BrushKind Kind, double Diameter, double Opacity, Color Color, PaintBlendMode Blend);

/// <summary>A sparse pixel canvas. Brush strokes and their undo steps can cross any number of tiles.</summary>
public sealed class PaintCanvas(Matrix canvasToLevel, PixelRect original = default) : IDisposable
{
    public const int MaxSize = 4000;
    private const int TileSize = 250;

    private readonly Dictionary<(int X, int Y), PaintTile> _tiles = new();
    private readonly HashSet<PaintTile> _touched = new();
    private readonly List<List<PaintTile.UndoStep>> _undo = new();

    private BrushSettings _brush;
    private Point? _lastDab;

    public Matrix CanvasToLevel { get; } = canvasToLevel;
    public PixelRect Original { get; } = original;
    public bool ClipToOriginal { get; set; }
    public PixelRect? PaintedBounds { get; private set; }

    public double PixelScale => Math.Sqrt(Math.Abs(CanvasToLevel.M11 * CanvasToLevel.M22 - CanvasToLevel.M12 * CanvasToLevel.M21));
    private double Radius => Math.Max(0.5, _brush.Diameter / 2 / Math.Max(1e-6, PixelScale));

    public Point LevelToCanvas(Point level) => CanvasToLevel.Invert().Transform(level);

    public void Load(IEnumerable<Rect> sources, Func<PixelRect, byte[]> rasterize)
    {
        foreach (var key in sources.SelectMany(source => TilesIn(PixelBounds(source).Intersect(Original))).Distinct())
        {
            var area = TileArea(key);
            var region = Original.Intersect(area);
            var tile = GetOrAdd(key);
            tile.Load(region, rasterize(region));
        }
        PaintedBounds = Original;
    }

    public void BeginStroke(BrushSettings brush, Point point)
    {
        EndStroke();
        _brush = brush;
        _lastDab = point;
        Dab(point);
    }

    public void StrokeTo(Point point)
    {
        if (_lastDab is not { } last)
            return;
        double spacing = Math.Max(0.5, Radius * (_brush.Kind == BrushKind.Hard ? 0.12 : 0.18));
        var delta = (Vector)(point - last);
        while (delta.Length >= spacing)
        {
            last += delta * (spacing / delta.Length);
            Dab(last);
            delta = (Vector)(point - last);
        }
        _lastDab = last;
    }

    public void Spray()
    {
        if (_brush.Kind == BrushKind.Airbrush && _lastDab is { } point)
            Dab(point);
    }

    private void Dab(Point point)
    {
        double radius = Radius;
        var bounds = PixelBounds(new Rect(point.X - radius - 1, point.Y - radius - 1, 2 * radius + 2, 2 * radius + 2));
        foreach (var tile in PaintTiles(bounds))
            tile.Dab(new Point(point.X - tile.Area.X, point.Y - tile.Area.Y), radius);
    }

    public void FillShape(BrushSettings brush, IReadOnlyList<Point> polygon)
    {
        if (polygon.Count < 3)
            return;
        EndStroke();
        _brush = brush;
        var bounds = new Rect(new Point(polygon.Min(p => p.X), polygon.Min(p => p.Y)),
                              new Point(polygon.Max(p => p.X), polygon.Max(p => p.Y)));
        foreach (var tile in PaintTiles(PixelBounds(bounds)))
        {
            var offset = new Vector(-tile.Area.X, -tile.Area.Y);
            tile.FillShape(brush, polygon.Select(p => p + offset).ToArray(), bounds.Translate(offset));
        }
        EndStroke();
    }

    private IEnumerable<PaintTile> PaintTiles(PixelRect bounds)
    {
        foreach (var key in TilesIn(ClipToOriginal ? bounds.Intersect(Original) : bounds))
        {
            if (!_tiles.TryGetValue(key, out var tile))
            {
                if (ClipToOriginal || _brush.Blend == PaintBlendMode.Erase && _brush.Kind != BrushKind.Blur)
                    continue;
                tile = GetOrAdd(key);
            }
            if (_touched.Add(tile))
                tile.BeginStroke(_brush, Radius);
            yield return tile;
        }
    }

    public void EndStroke()
    {
        _lastDab = null;
        if (_touched.Count == 0)
            return;
        var step = new List<PaintTile.UndoStep>();
        foreach (var tile in _touched)
        {
            if (tile.EndStroke() is { } saved)
                step.Add(saved);
        }
        _touched.Clear();
        if (step.Count == 0)
            return;
        _undo.Add(step);
        if (_undo.Count > 40)
            _undo.RemoveAt(0);
        RefreshBounds();
    }

    public bool Undo()
    {
        if (_lastDab != null || _undo.Count == 0)
            return false;
        foreach (var patch in _undo[^1])
            patch.Restore();
        _undo.RemoveAt(_undo.Count - 1);
        RefreshBounds();
        return true;
    }

    private void RefreshBounds()
    {
        PaintedBounds = Original.Width > 0 ? Original : null;
        foreach (var tile in _tiles.Values)
            if (tile.ContentBounds() is { } rect)
                PaintedBounds = PaintedBounds is { } bounds ? bounds.Union(rect) : rect;
    }

    public IReadOnlyList<PixelRect> ExportRegions(bool keepOriginal)
    {
        var regions = new Dictionary<(int X, int Y), PixelRect>();
        PixelRect? all = keepOriginal ? Original : null;
        foreach (var (key, tile) in _tiles)
        {
            if (tile.ContentBounds() is not { } rect)
                continue;
            all = all is { } bounds ? bounds.Union(rect) : rect;
            var segment = (TileIndex(key.X, MaxSize / TileSize), TileIndex(key.Y, MaxSize / TileSize));
            regions[segment] = regions.TryGetValue(segment, out var existing) ? existing.Union(rect) : rect;
        }
        if (all is not { } crop)
            return Array.Empty<PixelRect>();
        if (crop.Width <= MaxSize && crop.Height <= MaxSize)
            return new[] { crop };

        if (regions.Count == 0 && keepOriginal)
            return new[] { new PixelRect(0, 0, 1, 1) };

        return regions.OrderBy(t => t.Key == (0, 0) ? 0 : 1).ThenBy(t => t.Key.Y).ThenBy(t => t.Key.X)
            .Select(t => t.Value).ToArray();
    }

    public IEnumerable<(PixelRect Area, WriteableBitmap Bitmap)> VisibleTiles(Rect visible)
    {
        var bounds = PixelBounds(visible);
        foreach (var tile in _tiles.Values)
            if (tile.Area.Intersect(bounds) is { Width: > 0, Height: > 0 } &&
                (_touched.Contains(tile) || tile.ContentBounds() != null))
                yield return (tile.Area, tile.GetBitmap());
    }

    internal byte[] ReadPixels(PixelRect region, bool beforeStroke = false)
    {
        var data = new byte[region.Width * region.Height * 4];
        foreach (var key in TilesIn(region))
            if (_tiles.TryGetValue(key, out var tile))
                tile.ReadPixels(region, data, beforeStroke);
        return data;
    }

    public byte[] EncodePng(PixelRect rect)
    {
        var data = ReadPixels(rect);
        using var bitmap = new WriteableBitmap(new PixelSize(rect.Width, rect.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var fb = bitmap.Lock())
            for (int y = 0; y < rect.Height; y++)
                Marshal.Copy(data, y * rect.Width * 4, fb.Address + y * fb.RowBytes, rect.Width * 4);
        using var stream = new System.IO.MemoryStream();
        bitmap.Save(stream, new PngBitmapEncoderOptions());
        return stream.ToArray();
    }

    private PaintTile GetOrAdd((int X, int Y) key)
    {
        if (!_tiles.TryGetValue(key, out var tile))
            _tiles.Add(key, tile = new PaintTile(this, TileArea(key)));
        return tile;
    }

    private static PixelRect TileArea((int X, int Y) key) =>
        new(key.X * TileSize, key.Y * TileSize, TileSize, TileSize);

    private static int TileIndex(int pixel, int size) => (int)Math.Floor(pixel / (double)size);

    private static IEnumerable<(int X, int Y)> TilesIn(PixelRect area)
    {
        if (area.Width <= 0 || area.Height <= 0)
            yield break;
        int left = TileIndex(area.X, TileSize), right = TileIndex(area.Right - 1, TileSize);
        int top = TileIndex(area.Y, TileSize), bottom = TileIndex(area.Bottom - 1, TileSize);
        for (int y = top; y <= bottom; y++)
            for (int x = left; x <= right; x++)
                yield return (x, y);
    }

    private static PixelRect PixelBounds(Rect area)
    {
        int x = (int)Math.Floor(area.X), y = (int)Math.Floor(area.Y);
        return new PixelRect(x, y, (int)Math.Ceiling(area.Right) - x, (int)Math.Ceiling(area.Bottom) - y);
    }

    public void Dispose()
    {
        foreach (var tile in _tiles.Values)
            tile.Dispose();
    }
}
