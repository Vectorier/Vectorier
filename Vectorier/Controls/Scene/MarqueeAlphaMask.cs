using System;
using System.Collections;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Vectorier.Controls.Scene;

internal sealed class MarqueeAlphaMask
{
    private const int TileSize = 16;
    private static readonly ConditionalWeakTable<Bitmap, MarqueeAlphaMask> Masks = new();

    private readonly int _width;
    private readonly int _tilesWide;
    private readonly BitArray _visible;
    private readonly byte[] _tiles;

    private MarqueeAlphaMask(Bitmap bitmap)
    {
        var size = bitmap.PixelSize;
        _width = size.Width;
        _tilesWide = (_width + TileSize - 1) / TileSize;
        _visible = new BitArray(checked(_width * size.Height));
        _tiles = new byte[_tilesWide * ((size.Height + TileSize - 1) / TileSize)];

        using var converted = new WriteableBitmap(size, bitmap.Dpi, PixelFormat.Bgra8888, AlphaFormat.Premul);
        using var frame = converted.Lock();
        bitmap.CopyPixels(frame);

        var row = new byte[_width * 4];
        for (int y = 0; y < size.Height; y++)
        {
            Marshal.Copy(frame.Address + y * frame.RowBytes, row, 0, row.Length);
            for (int x = 0; x < _width; x++)
            {
                bool visible = row[x * 4 + 3] != 0;
                _visible[y * _width + x] = visible;
                _tiles[y / TileSize * _tilesWide + x / TileSize] |= visible ? (byte)1 : (byte)2;
            }
        }
    }

    public static bool Overlaps(Bitmap bitmap, Rect frame, Point[] marquee)
    {
        frame = frame.Intersect(new Rect(0, 0, bitmap.PixelSize.Width, bitmap.PixelSize.Height));
        if (!SceneRenderer.MarqueeOverlaps(marquee, frame))
            return false;
        if (bitmap.AlphaFormat == AlphaFormat.Opaque)
            return true;

        try
        {
            return Masks.GetValue(bitmap, static b => new MarqueeAlphaMask(b)).Intersects(frame, marquee);
        }
        catch (Exception ex) when (ex is NotSupportedException or ArgumentException or ObjectDisposedException)
        {
            System.Diagnostics.Debug.WriteLine($"[Marquee] {ex.Message}");
            return false;
        }
    }

    private bool Intersects(Rect frame, Point[] marquee)
    {
        var bounds = frame.Intersect(SceneRenderer.PolygonBounds(marquee));
        int left = (int)Math.Floor(bounds.Left);
        int right = (int)Math.Ceiling(bounds.Right);
        int top = (int)Math.Floor(bounds.Top);
        int bottom = (int)Math.Ceiling(bounds.Bottom);

        // Empty tiles skip whole stretches of transparent pixels.
        for (int ty = top / TileSize; ty * TileSize < bottom; ty++)
        {
            for (int tx = left / TileSize; tx * TileSize < right; tx++)
            {
                byte tile = _tiles[ty * _tilesWide + tx];
                if ((tile & 1) == 0)
                    continue;
                var area = new Rect(tx * TileSize, ty * TileSize, TileSize, TileSize).Intersect(bounds);
                if (!SceneRenderer.MarqueeOverlaps(marquee, area))
                    continue;
                if (tile == 1)
                    return true;

                for (int y = (int)Math.Floor(area.Top); y < (int)Math.Ceiling(area.Bottom); y++)
                {
                    for (int x = (int)Math.Floor(area.Left); x < (int)Math.Ceiling(area.Right); x++)
                    {
                        if (_visible[y * _width + x] &&
                            SceneRenderer.MarqueeOverlaps(marquee, new Rect(x, y, 1, 1).Intersect(frame)))
                            return true;
                    }
                }
            }
        }
        return false;
    }
}
