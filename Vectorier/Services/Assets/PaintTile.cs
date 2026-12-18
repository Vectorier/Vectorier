using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Vectorier.Services.Assets;

internal sealed class PaintTile(PaintCanvas canvas, PixelRect area) : IDisposable
{
    private readonly PaintCanvas _canvas = canvas;
    private readonly byte[] _pixels = new byte[area.Width * area.Height * 4];
    private byte[]? _base;
    private float[]? _mask;
    private byte[]? _blurred;
    private bool[]? _blurTiles;
    private int _blurTilesX, _blurRadius;
    private const int BlurTile = 128;
    private byte[]? _clipAlpha;
    private PixelRect _strokeRect;
    private BrushSettings _brush;
    private WriteableBitmap? _bitmap;
    private PixelRect? _bitmapDirty;
    private PixelRect? _contentBounds;
    private bool _boundsDirty;

    public PixelRect Area { get; } = area;
    private int Width => Area.Width;
    private int Height => Area.Height;
    private bool ClipToOriginal => _canvas.ClipToOriginal;
    private PixelRect LocalArea => new(0, 0, Width, Height);

    public void Load(PixelRect region, byte[] pixels)
    {
        int x = region.X - Area.X, y = region.Y - Area.Y;
        _clipAlpha = new byte[Width * Height];
        for (int row = 0; row < region.Height; row++)
        {
            int source = row * region.Width;
            int dest = (row + y) * Width + x;
            Buffer.BlockCopy(pixels, source * 4, _pixels, dest * 4, region.Width * 4);
            for (int col = 0; col < region.Width; col++)
                _clipAlpha[dest + col] = pixels[(source + col) * 4 + 3];
        }
        MarkBitmapDirty(new PixelRect(x, y, region.Width, region.Height));
    }

    public PixelRect? ContentBounds()
    {
        if (!_boundsDirty)
            return _contentBounds;

        int minX = Width, minY = Height, maxX = -1, maxY = -1;
        for (int y = 0; y < Height; y++)
        for (int x = 0; x < Width; x++)
        {
            if (_pixels[(y * Width + x) * 4 + 3] == 0)
                continue;
            minX = Math.Min(minX, x);
            minY = Math.Min(minY, y);
            maxX = Math.Max(maxX, x);
            maxY = Math.Max(maxY, y);
        }
        _boundsDirty = false;
        _contentBounds = maxX < 0 ? null : new PixelRect(Area.X + minX, Area.Y + minY, maxX - minX + 1, maxY - minY + 1);
        return _contentBounds;
    }

    public void ReadPixels(PixelRect region, byte[] dest, bool beforeStroke)
    {
        var intersection = Area.Intersect(region);
        var source = beforeStroke ? _base ?? _pixels : _pixels;
        for (int y = intersection.Y; y < intersection.Bottom; y++)
        {
            int sourceOffset = (y - Area.Y) * Width + intersection.X - Area.X;
            int destOffset = (y - region.Y) * region.Width + intersection.X - region.X;
            Buffer.BlockCopy(source, sourceOffset * 4, dest, destOffset * 4, intersection.Width * 4);
        }
    }

    public void BeginStroke(BrushSettings brush, double radius)
    {
        _brush = brush;
        _strokeRect = default;
        _base = (byte[])_pixels.Clone();
        if (!brush.Kind.IsShape())
            _mask = new float[Width * Height];
        if (brush.Kind == BrushKind.Blur)
        {
            _blurred = new byte[_pixels.Length];
            _blurRadius = Math.Clamp((int)Math.Round(radius / 3), 1, 32);
            _blurTilesX = (Width + BlurTile - 1) / BlurTile;
            _blurTiles = new bool[_blurTilesX * ((Height + BlurTile - 1) / BlurTile)];
        }
    }

    public UndoStep? EndStroke()
    {
        var rect = _strokeRect;
        byte[]? saved = null;
        if (rect.Width > 0 && rect.Height > 0)
        {
            saved = new byte[rect.Width * rect.Height * 4];
            for (int y = 0; y < rect.Height; y++)
                Buffer.BlockCopy(_base!, ((rect.Y + y) * Width + rect.X) * 4, saved, y * rect.Width * 4, rect.Width * 4);
        }
        _base = null;
        _mask = null;
        _blurred = null;
        _blurTiles = null;
        return saved == null ? null : new UndoStep(this, rect, saved);
    }

    internal sealed record UndoStep(PaintTile Tile, PixelRect Rect, byte[] Pixels)
    {
        public void Restore()
        {
            for (int y = 0; y < Rect.Height; y++)
                Buffer.BlockCopy(Pixels, y * Rect.Width * 4, Tile._pixels, ((Rect.Y + y) * Tile.Width + Rect.X) * 4, Rect.Width * 4);
            Tile.MarkBitmapDirty(Rect);
        }
    }

    public void Dab(Point c, double r)
    {
        var limit = LocalArea;
        int x0 = Math.Max(limit.X, (int)Math.Floor(c.X - r - 1));
        int y0 = Math.Max(limit.Y, (int)Math.Floor(c.Y - r - 1));
        int x1 = Math.Min(limit.Right, (int)Math.Ceiling(c.X + r + 1));
        int y1 = Math.Min(limit.Bottom, (int)Math.Ceiling(c.Y + r + 1));
        if (x1 <= x0 || y1 <= y0)
            return;

        float opacity = (float)Math.Clamp(_brush.Opacity, 0, 1);
        // Airbrush flow: each spray adds a small part of the way towards the opacity.
        float flow = 0.1f;
        var color = _brush.Color;
        float sr = color.R / 255f, sg = color.G / 255f, sb = color.B / 255f;
        var blend = _brush.Blend;
        double rr = r * r;

        for (int y = y0; y < y1; y++)
        {
            double dy = y + 0.5 - c.Y;
            for (int x = x0; x < x1; x++)
            {
                double dx = x + 0.5 - c.X;
                double d2 = dx * dx + dy * dy;
                float a;
                switch (_brush.Kind)
                {
                    case BrushKind.Hard:
                        if (d2 > (r + 1) * (r + 1)) continue;
                        a = (float)Math.Clamp(r - Math.Sqrt(d2) + 0.5, 0, 1);
                        break;
                    default:
                        if (d2 >= rr) continue;
                        double t = 1 - d2 / rr;
                        a = (float)(t * t);
                        break;
                }
                if (a <= 0)
                    continue;
                int i = y * Width + x;
                if (ClipToOriginal)
                {
                    byte clip = _clipAlpha?[i] ?? 0;
                    if (clip == 0)
                        continue;
                    a *= clip / 255f;
                }
                float m = _mask![i];
                float next = _brush.Kind == BrushKind.Airbrush
                    ? m + (opacity - m) * a * flow
                    : Math.Max(m, a * opacity);
                if (next <= m)
                    continue;
                _mask![i] = next;
                if (_blurred != null)
                {
                    EnsureBlurred(x, y);
                    Mix(i * 4, next);
                }
                else
                    Composite(i * 4, next, sr, sg, sb, blend);
            }
        }

        var dab = new PixelRect(x0, y0, x1 - x0, y1 - y0);
        _strokeRect = _strokeRect.Width <= 0 ? dab : _strokeRect.Union(dab);
        MarkBitmapDirty(dab);
    }

    /// <summary>Blur: the starting pixel faded towards its blurred value (premultiplied, so edges stay clean).</summary>
    private void Mix(int o, float m)
    {
        var blurred = _blurred!;
        for (int c = 0; c < 4; c++)
            _pixels[o + c] = (byte)Math.Clamp((int)(_base![o + c] + (blurred[o + c] - _base![o + c]) * m + 0.5f), 0, 255);
    }

    /// <summary>Blurs the tile holding (x, y) if it is not done yet (from the pixels the stroke started with).</summary>
    private void EnsureBlurred(int x, int y)
    {
        int tx = x / BlurTile, ty = y / BlurTile, index = ty * _blurTilesX + tx;
        if (_blurTiles![index])
            return;
        _blurTiles[index] = true;
        // The tile plus a margin covering how far the two box passes reach.
        int margin = _blurRadius * 2 + 1;
        int x0 = tx * BlurTile - margin, y0 = ty * BlurTile - margin;
        int x1 = Math.Min(Width, (tx + 1) * BlurTile) + margin, y1 = Math.Min(Height, (ty + 1) * BlurTile) + margin;
        int w = x1 - x0, h = y1 - y0;
        var region = _canvas.ReadPixels(new PixelRect(Area.X + x0, Area.Y + y0, w, h), beforeStroke: true);
        var blurred = BlurCopy(region, w, h, _blurRadius);
        int cx0 = tx * BlurTile, cy0 = ty * BlurTile;
        int cx1 = Math.Min(Width, cx0 + BlurTile), cy1 = Math.Min(Height, cy0 + BlurTile);
        for (int row = cy0; row < cy1; row++)
            Buffer.BlockCopy(blurred, ((row - y0) * w + (cx0 - x0)) * 4, _blurred!, (row * Width + cx0) * 4, (cx1 - cx0) * 4);
    }

    /// <summary>Two box blurs in each direction (close to a Gaussian), rows and columns in parallel.</summary>
    private static byte[] BlurCopy(byte[] source, int width, int height, int radius)
    {
        var a = (byte[])source.Clone();
        var b = new byte[source.Length];
        for (int pass = 0; pass < 2; pass++)
        {
            BoxBlur(a, b, width, height, radius, horizontal: true);
            BoxBlur(b, a, width, height, radius, horizontal: false);
        }
        return a;
    }

    private static void BoxBlur(byte[] src, byte[] dst, int width, int height, int r, bool horizontal)
    {
        int lines = horizontal ? height : width;
        int length = horizontal ? width : height;
        int step = horizontal ? 4 : width * 4;
        System.Threading.Tasks.Parallel.For(0, lines, line =>
        {
            int start = horizontal ? line * width * 4 : line * 4;
            float scale = 1f / (2 * r + 1);
            for (int c = 0; c < 4; c++)
            {
                // Running sum over the window, edges clamped.
                int sum = 0;
                for (int k = -r; k <= r; k++)
                    sum += src[start + Math.Clamp(k, 0, length - 1) * step + c];
                for (int i = 0; i < length; i++)
                {
                    dst[start + i * step + c] = (byte)(sum * scale + 0.5f);
                    int outIndex = Math.Clamp(i - r, 0, length - 1);
                    int inIndex = Math.Clamp(i + r + 1, 0, length - 1);
                    sum += src[start + inIndex * step + c] - src[start + outIndex * step + c];
                }
            }
        });
    }

    /// <summary>Base pixel (from before the stroke) covered by the stroke mask <paramref name="m"/>.</summary>
    private void Composite(int o, float m, float sr, float sg, float sb, PaintBlendMode blend)
    {
        float bb = _base![o] / 255f, bg = _base![o + 1] / 255f, br = _base![o + 2] / 255f, ba = _base![o + 3] / 255f;
        float outR, outG, outB, outA;
        if (blend == PaintBlendMode.Erase)
        {
            float k = 1 - m;
            outR = br * k; outG = bg * k; outB = bb * k; outA = ba * k;
        }
        else
        {
            // Unpremultiplied base color for the blend function.
            float cr = ba > 0 ? br / ba : 0, cg = ba > 0 ? bg / ba : 0, cb = ba > 0 ? bb / ba : 0;
            float fr = Blend(blend, cr, sr), fg = Blend(blend, cg, sg), fb = Blend(blend, cb, sb);
            // Where the base is transparent the brush color shows as is.
            float mixR = (1 - ba) * sr + ba * fr, mixG = (1 - ba) * sg + ba * fg, mixB = (1 - ba) * sb + ba * fb;
            outR = br * (1 - m) + mixR * m;
            outG = bg * (1 - m) + mixG * m;
            outB = bb * (1 - m) + mixB * m;
            outA = ba + m * (1 - ba);
        }
        _pixels[o] = ToByte(outB);
        _pixels[o + 1] = ToByte(outG);
        _pixels[o + 2] = ToByte(outR);
        _pixels[o + 3] = ToByte(outA);
    }

    private static float Blend(PaintBlendMode mode, float b, float s) => mode switch
    {
        PaintBlendMode.Multiply => b * s,
        PaintBlendMode.Screen => 1 - (1 - b) * (1 - s),
        PaintBlendMode.Overlay => b < 0.5f ? 2 * b * s : 1 - 2 * (1 - b) * (1 - s),
        PaintBlendMode.Darken => Math.Min(b, s),
        PaintBlendMode.Lighten => Math.Max(b, s),
        PaintBlendMode.Add => Math.Min(1, b + s),
        _ => s,
    };

    private static byte ToByte(float v) => (byte)Math.Clamp((int)(v * 255f + 0.5f), 0, 255);

    public void FillShape(BrushSettings brush, Point[] points, Rect bounds)
    {
        var limit = LocalArea;
        int x0 = Math.Max(limit.X, (int)Math.Floor(bounds.Left)), x1 = Math.Min(limit.Right, (int)Math.Ceiling(bounds.Right));
        int y0 = Math.Max(limit.Y, (int)Math.Floor(bounds.Top)), y1 = Math.Min(limit.Bottom, (int)Math.Ceiling(bounds.Bottom));
        if (x1 > x0 && y1 > y0)
        {
            float opacity = (float)Math.Clamp(brush.Opacity, 0, 1);
            var color = brush.Color;
            float sr = color.R / 255f, sg = color.G / 255f, sb = color.B / 255f;
            int width = x1 - x0;
            System.Threading.Tasks.Parallel.For(y0, y1, () => new float[width], (y, _, coverage) =>
            {
                RowCoverage(points, y, x0, coverage);
                for (int x = x0; x < x1; x++)
                {
                    float a = Math.Min(1f, coverage[x - x0]) * opacity;
                    if (a <= 0)
                        continue;
                    int i = y * Width + x;
                    if (ClipToOriginal)
                        a *= (_clipAlpha?[i] ?? 0) / 255f;
                    if (a > 0)
                        Composite(i * 4, a, sr, sg, sb, brush.Blend);
                }
                return coverage;
            }, _ => { });
            _strokeRect = new PixelRect(x0, y0, width, y1 - y0);
            MarkBitmapDirty(_strokeRect);
        }
    }

    /// <summary>
    /// How much of each pixel of row <paramref name="y"/> (from <paramref name="x0"/>) the polygon covers: exact
    /// across, four samples down (non-zero winding).
    /// </summary>
    private static void RowCoverage(Point[] points, int y, int x0, float[] coverage)
    {
        const int Samples = 4;
        Array.Clear(coverage);
        int x1 = x0 + coverage.Length;
        var crossings = new List<(double X, int Dir)>();
        for (int s = 0; s < Samples; s++)
        {
            double sy = y + (s + 0.5) / Samples;
            crossings.Clear();
            for (int i = 0; i < points.Length; i++)
            {
                var a = points[i];
                var b = points[(i + 1) % points.Length];
                if ((a.Y <= sy) == (b.Y <= sy))
                    continue;
                crossings.Add((a.X + (sy - a.Y) * (b.X - a.X) / (b.Y - a.Y), b.Y > a.Y ? 1 : -1));
            }
            crossings.Sort((l, r) => l.X.CompareTo(r.X));
            int winding = 0;
            double start = 0;
            foreach (var (x, dir) in crossings)
            {
                int before = winding;
                winding += dir;
                if (before == 0)
                    start = x;
                else if (winding == 0)
                {
                    // Span [start, x): each pixel gets the part of it the span covers.
                    double from = Math.Max(start, x0), to = Math.Min(x, x1);
                    for (int px = (int)Math.Floor(from); px < to; px++)
                        coverage[px - x0] += (float)((Math.Min(px + 1, to) - Math.Max(px, from)) / Samples);
                }
            }
        }
    }

    private void MarkBitmapDirty(PixelRect rect)
    {
        _boundsDirty = true;
        _bitmapDirty = _bitmapDirty is { } d ? d.Union(rect) : rect;
    }

    /// <summary>The canvas as a bitmap for drawing, updated with what changed since the last call.</summary>
    public WriteableBitmap GetBitmap()
    {
        if (_bitmap == null)
        {
            _bitmap = new WriteableBitmap(new PixelSize(Width, Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
            _bitmapDirty = new PixelRect(0, 0, Width, Height);
        }
        if (_bitmapDirty is { } dirty)
        {
            _bitmapDirty = null;
            using var fb = _bitmap.Lock();
            int rowBytes = fb.RowBytes;
            for (int y = dirty.Y; y < dirty.Bottom; y++)
                Marshal.Copy(_pixels, (y * Width + dirty.X) * 4, fb.Address + y * rowBytes + dirty.X * 4, dirty.Width * 4);
        }
        return _bitmap;
    }

    public void Dispose() => _bitmap?.Dispose();
}
