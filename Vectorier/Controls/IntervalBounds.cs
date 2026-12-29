using System;
using System.Globalization;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Vectorier.ViewModels.Editor;

namespace Vectorier.Controls;

// Interval rectangles are relative to the runner's center of mass.
public sealed class IntervalBounds(MovesEditorViewModel editor, XElement interval) : Control
{
    private Point _low = Read(interval, "LT", new Point(-100, -150));
    private Point _high = Read(interval, "RB", new Point(100, 150));
    private static readonly Cursor DiagonalLeft = new(StandardCursorType.TopLeftCorner);
    private static readonly Cursor DiagonalRight = new(StandardCursorType.TopRightCorner);
    private Point? _corner;
    private Point _opposite;
    private double _scale;

    private static Point Read(XElement node, string name, Point fallback)
    {
        var values = node.Attribute(name)?.Value.Split('|');
        return values is [var a, var b] && double.TryParse(a, CultureInfo.InvariantCulture, out double x)
            && double.TryParse(b, CultureInfo.InvariantCulture, out double y) && double.IsFinite(x) && double.IsFinite(y)
            ? new Point(x, y) : fallback;
    }

    private Point Screen(Point p) => new Rect(Bounds.Size).Center + p * _scale;
    private Rect Box => new(Screen(_low), Screen(_high));

    public override void Render(DrawingContext context)
    {
        if (Bounds.Width <= 24) return;
        if (_corner == default)
        {
            double width = Math.Max(100, Math.Max(Math.Abs(_low.X), Math.Abs(_high.X)));
            double height = Math.Max(150, Math.Max(Math.Abs(_low.Y), Math.Abs(_high.Y)));
            _scale = Math.Min((Bounds.Width - 24) / (width * 2), (Bounds.Height - 24) / (height * 2));
        }
        context.FillRectangle(Brushes.AliceBlue, new Rect(Bounds.Size));
        if (editor.HasPose && editor.Model?.Placed is { } pose)
        {
            var com = pose.Object.CenterOfMassNode.Start;
            context.DrawGeometry(Brushes.SlateGray, null, pose.Draw(p => Screen(new Point(p.X - com.X, p.Y - com.Y)), _scale, out _));
        }
        var rect = Box;
        context.DrawRectangle(Brush.Parse("#221268BE"), new Pen(Brushes.SteelBlue, 2), rect);
        foreach (var point in new[] { rect.TopLeft, rect.TopRight, rect.BottomLeft, rect.BottomRight })
            context.DrawEllipse(Brushes.SteelBlue, new Pen(Brushes.White), point, 5, 5);
    }

    private Point? CornerAt(Point p)
    {
        var rect = Box;
        bool left = p.X <= rect.Center.X;
        bool top = p.Y <= rect.Center.Y;
        var corner = new Point(left ? rect.Left : rect.Right, top ? rect.Top : rect.Bottom);
        if (Math.Abs(corner.X - p.X) > 10 || Math.Abs(corner.Y - p.Y) > 10)
        {
            Cursor = null;
            return null;
        }
        Cursor = left == top ? DiagonalLeft : DiagonalRight;
        return corner;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || CornerAt(e.GetPosition(this)) is not { } point) return;
        var rect = Box;
        _corner = point;
        _opposite = point == rect.TopLeft ? _high : point == rect.BottomRight ? _low
            : point == rect.BottomLeft ? new Point(_high.X, _low.Y) : new Point(_low.X, _high.Y);
        e.Pointer.Capture(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (_corner == null || e.Pointer.Captured != this)
        {
            CornerAt(e.GetPosition(this));
            return;
        }
        var p = e.GetPosition(this) - Screen(default);
        double x = Math.Round(p.X / _scale), y = Math.Round(p.Y / _scale);
        if (x == _opposite.X || y == _opposite.Y) return;
        Cursor = (x < _opposite.X) == (y < _opposite.Y) ? DiagonalLeft : DiagonalRight;
        _low = new Point(Math.Min(x, _opposite.X), Math.Min(y, _opposite.Y));
        _high = new Point(Math.Max(x, _opposite.X), Math.Max(y, _opposite.Y));
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (_corner == null || e.Pointer.Captured != this) return;
        static string Pair(Point point) => FormattableString.Invariant($"{point.X}|{point.Y}");
        var low = Pair(_low);
        var high = Pair(_high);
        e.Pointer.Capture(null);
        editor.SetValues(interval, ("LT", low), ("RB", high));
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        _corner = default;
        _low = Read(interval, "LT", _low);
        _high = Read(interval, "RB", _high);
        InvalidateVisual();
    }
}
