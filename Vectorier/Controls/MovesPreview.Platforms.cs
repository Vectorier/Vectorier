using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Vectorier.Controls.Scene;
using Vectorier.Models.Scene;
using Vectorier.ViewModels.Editor;

namespace Vectorier.Controls;

public sealed partial class MovesPreview
{
    private readonly HashSet<SceneElement> _selection = new();
    private readonly Dictionary<SceneElement, Rect> _starts = new();
    private readonly SceneRenderer.Labels _labels = new();
    private readonly Dictionary<TrapezoidElement, double> _baseHeights = new();
    private readonly PlatformElement _floorView = new();
    private SceneElement[] _clipboard = [];
    private Rect _original;
    private RectHandle _edge;
    private static readonly Pen GripOutline = new(Brush.Parse("#1E88E5"), 1.5);
    private static readonly Pen RectOutline = new(Brush.Parse("#1E88E5"));
    private static readonly IBrush BoxFill = Brush.Parse("#202782E0");
    private static readonly IBrush MarkerLabel = Brush.Parse("#D528343D");
    private static readonly Cursor Moving = new(StandardCursorType.SizeAll);
    private static readonly Cursor Horizontal = new(StandardCursorType.SizeWestEast);
    private static readonly Cursor Vertical = new(StandardCursorType.SizeNorthSouth);
    private static readonly Cursor DiagonalLeft = new(StandardCursorType.TopLeftCorner);
    private static readonly Cursor DiagonalRight = new(StandardCursorType.TopRightCorner);

    public bool HasSelection => _selection.Count > 0;
    public event Action? SelectionChanged;
    public AreaElement? SelectedArea => _selection.Count == 1 ? _selection.First() as AreaElement : null;
    public TrapezoidElement? SelectedTrapezoid => _selection.Count == 1 ? _selection.First() as TrapezoidElement : null;
    private bool AtBase(Point point) => SelectedTrapezoid != null &&
        Math.Abs(point.X - SelectionRect.Center.X) <= 7 && Math.Abs(point.Y - SelectionRect.Bottom) <= 7;

    public bool CanPaste => _clipboard.Length > 0;

    public void PruneSelection()
    {
        if (DataContext is MovesEditorViewModel vm && _selection.RemoveWhere(p => !vm.Platforms.Contains(p)) > 0)
            SelectionChanged?.Invoke();
    }

    private static Rect BoundsOf(SceneElement p) => new(p.X, p.Y, p.Width, p.Height);
    private static Rect Combined(IEnumerable<Rect> rectangles) => rectangles.Aggregate((a, b) => a.Union(b));
    private Rect ScreenRect(Rect r) => new(Origin + r.Position * _scale, r.Size * _scale);
    private Rect SelectionRect => ScreenRect(Combined(_selection.Select(BoundsOf)));
    private static Point[] Corners(Rect r) => [r.TopLeft, r.TopRight, r.BottomLeft, r.BottomRight];

    private static void SetRect(SceneElement p, Rect r)
    {
        p.X = r.X;
        p.Y = r.Y;
        p.Width = r.Width;
        p.Height = r.Height;
    }

    private void DrawPlatforms(DrawingContext context, MovesEditorViewModel vm)
    {
        if (vm.FloorEnabled)
        {
            // Clip the baseplate horizontally before sending it to the renderer.
            SetRect(_floorView, new Rect((-Origin.X - 5) / _scale, vm.Floor.Y, (Bounds.Width + 10) / _scale, vm.Floor.Height));
            MovesPlatformRenderer.Draw(context, _floorView, Origin, _scale);
        }
        foreach (var platform in vm.Platforms)
        {
            var box = MovesPlatformRenderer.Draw(context, platform, Origin, _scale, !vm.Playing && _selection.Contains(platform));
            if (platform is AreaElement area && new Rect(Bounds.Size).Intersects(box))
                _labels.DrawArea(context, area, box);
        }

        if (ShowNodes && Tool == PreviewTool.Detectors && DebugState(vm).BoundPlatform is { } platformBounds)
            SceneRenderer.DrawBoundPlatform(context, [Screen(platformBounds.A), Screen(platformBounds.B),
                Screen(platformBounds.C), Screen(platformBounds.D)]);

        if (HasSelection && !vm.Playing && _selection.All(p => p.CanResize))
        {
            var rect = SelectionRect;
            if (_selection.Count > 1) context.DrawRectangle(null, RectOutline, rect);
            foreach (var point in Corners(rect))
                context.DrawEllipse(Brushes.White, GripOutline, point, 4.5, 4.5);
            if (rect.Width >= 36)
                foreach (var y in new[] { rect.Top, rect.Bottom })
                    context.DrawEllipse(Brushes.White, GripOutline, new Point(rect.Center.X, y), 3, 3);
            if (SelectedTrapezoid != null)
                context.DrawRectangle(Brushes.White, GripOutline, new Rect(rect.Center.X - 4, rect.Bottom - 4, 8, 8));
            if (rect.Height >= 36)
                foreach (var x in new[] { rect.Left, rect.Right })
                    context.DrawEllipse(Brushes.White, GripOutline, new Point(x, rect.Center.Y), 3, 3);
        }
        if (_gesture == Gesture.Base && SelectedTrapezoid is { } slope)
            DrawLabel(context, $"Base  {slope.BaseHeight:0}", SelectionRect);
        if (_gesture == Gesture.Resize && HasSelection && _dragged)
        {
            var size = Combined(_selection.Select(BoundsOf));
            DrawLabel(context, $"{size.Width:0} × {size.Height:0}", SelectionRect);
        }
        if (_gesture == Gesture.Marquee)
            context.DrawRectangle(BoxFill, RectOutline, RectEx.Box(_press, _last));
    }

    private void DrawLabel(DrawingContext context, string label, Rect rect)
    {
        var text = new FormattedText(label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Play, 13, Brushes.White);
        double width = text.Width + 12;
        double x = Math.Clamp(rect.Center.X - width / 2, 4, Math.Max(4, Bounds.Width - width - 4));
        double y = rect.Top >= 32 ? rect.Top - 30 : rect.Bottom + 8;
        if (y + 22 > Bounds.Height) y = 6;
        var box = new Rect(x, y, width, 22);
        context.FillRectangle(MarkerLabel, box, 3);
        context.DrawText(text, box.Position + new Point(6, (box.Height - text.Height) / 2));
    }

    public void Deselect()
    {
        if (IsDragging) CancelDrag();
        if (HasSelection) Select([]);
    }

    private void Select(IEnumerable<SceneElement> platforms)
    {
        _selection.Clear();
        _selection.UnionWith(platforms);
        RedrawScene();
        SelectionChanged?.Invoke();
    }

    private bool CanEdit => DataContext is MovesEditorViewModel { Ready: true, Playing: false } && !IsDragging;

    public void SelectAllPlatforms()
    {
        if (CanEdit && DataContext is MovesEditorViewModel vm) Select(vm.Platforms);
    }

    public void CopyPlatforms()
    {
        if (CanEdit && HasSelection && DataContext is MovesEditorViewModel vm)
            _clipboard = vm.Platforms.Where(_selection.Contains).Select(p => p.Clone(false)).ToArray();
    }

    public void PastePlatforms()
    {
        if (!CanEdit || _clipboard.Length == 0) return;
        var center = World(new Rect(Bounds.Size).Center);
        var delta = center - Combined(_clipboard.Select(BoundsOf)).Center;
        AddCopies(_clipboard, delta);
    }

    public void DuplicatePlatform()
    {
        if (!CanEdit || !HasSelection || DataContext is not MovesEditorViewModel vm) return;
        double dx = Combined(_selection.Select(BoundsOf)).Width + 20;
        AddCopies(vm.Platforms.Where(_selection.Contains), new Point(dx, 0));
    }

    private void AddCopies(IEnumerable<SceneElement> source, Point delta)
    {
        var copies = source.Select(p => p.Clone(false)).ToArray();
        AddRects(copies.Select(p => new Rect(BoundsOf(p).Position + delta, BoundsOf(p).Size)), copies);
    }

    public void AddArea(Point? position = null)
    {
        if (!CanEdit || DataContext is not MovesEditorViewModel vm) return;
        var start = position ?? World(new Rect(Bounds.Size).Center) - new Point(75, 100);
        int index = 1;
        while (vm.Platforms.OfType<AreaElement>().Any(a => a.Name == $"Area{index}")) index++;
        AddRects([new Rect(start, new Size(150, 200))], [new AreaElement { Name = $"Area{index}" }]);
    }

    public void AddPlatform() => PlacePlatform(new PlatformElement { Width = 150, Height = 115 });

    public void AddTrapezoid(Point? position = null)
    {
        var slope = new TrapezoidElement { Width = 200, BaseHeight = 20 };
        slope.ApplySlopeAngle();
        if (position is { } point) AddRects([new Rect(point, new Size(slope.Width, slope.Height))], [slope]);
        else PlacePlatform(slope);
    }

    private void PlacePlatform(SceneElement element)
    {
        if (DataContext is not MovesEditorViewModel vm || !vm.Ready || IsDragging) return;
        vm.Stop();
        var center = World(new Rect(Bounds.Size).Center);
        double y = vm.FloorEnabled && Math.Abs(Origin.Y - Bounds.Height / 2) < Bounds.Height * .45 ? -element.Height : center.Y - element.Height / 2;
        // Leave room for the new grips, even after a previous platform was resized.
        var next = new Rect(Math.Round(center.X + 40), Math.Round(y), element.Width, element.Height);
        foreach (var p in vm.Platforms.OrderBy(p => p.X))
            if (next.Inflate(10).Intersects(BoundsOf(p)))
                next = new Rect(Math.Round(p.X + p.Width) + 20, next.Y, next.Width, next.Height);
        AddRects([next], [element]);
    }

    private void AddRects(IEnumerable<Rect> rects, SceneElement[]? elements = null)
    {
        if (DataContext is not MovesEditorViewModel vm || !CanEdit) return;
        vm.Stop();
        Focus();
        var group = rects.Select(r => new Rect(Math.Round(r.X), Math.Round(r.Y), r.Width, r.Height)).ToArray();
        if (group.Length == 0) return;
        var occupied = vm.Platforms.Select(BoundsOf).ToHashSet();
        double step = Combined(group).Width + 20, offset = 0;
        Rect Shift(Rect r) => new(r.X + offset, r.Y, r.Width, r.Height);
        while (group.Any(r => occupied.Contains(Shift(r)))) offset += step;
        var additions = group.Select((r, i) => (Platform: elements?[i] ?? new PlatformElement(), Before: (Rect?)null, After: (Rect?)Shift(r))).ToArray();
        vm.ChangePlatforms(additions);
        Select(additions.Select(x => x.Platform));
        if (HasSelection && !new Rect(Bounds.Size).Contains(SelectionRect.Inflate(10))) FitView();
    }

    public bool RemovePlatform()
    {
        if (!CanEdit || !HasSelection || DataContext is not MovesEditorViewModel vm) return false;
        vm.ChangePlatforms(vm.Platforms.Where(_selection.Contains)
            .Select(p => (p, (Rect?)BoundsOf(p), (Rect?)null)).ToArray());
        Deselect();
        return true;
    }

    public void MoveSelection(double dx, double dy)
    {
        if (!CanEdit || !HasSelection || DataContext is not MovesEditorViewModel vm) return;
        vm.ChangePlatforms(_selection.Select(p => (p, (Rect?)BoundsOf(p),
            (Rect?)new Rect(p.X + dx, p.Y + dy, p.Width, p.Height))).ToArray());
    }

    private SceneElement? HitPlatform(MovesEditorViewModel vm, Point p, int clicks = 1)
    {
        bool Hit(SceneElement platform)
        {
            var point = World(p);
            if (!BoundsOf(platform).Contains(point)) return false;
            if (platform is not TrapezoidElement slope) return true;
            double x = (point.X - slope.X) / slope.Width;
            return point.Y >= slope.Y + slope.SlopeHeight * (slope.TrapezoidType == 1 ? 1 - x : x);
        }
        if (clicks < 2) return vm.Platforms.LastOrDefault(Hit);
        var hits = vm.Platforms.Where(Hit).Reverse().ToArray();
        return hits.Length > 0 ? hits[(clicks - 1) % hits.Length] : null;
    }

    private RectHandle EdgeAt(Point p)
    {
        if (!HasSelection || _selection.Any(p => !p.CanResize)) return RectHandle.None;
        Rect box = SelectionRect;
        if (!box.Inflate(8).Contains(p)) return RectHandle.None;
        double x = Math.Min(Math.Abs(p.X - box.Left), Math.Abs(p.X - box.Right));
        double y = Math.Min(Math.Abs(p.Y - box.Top), Math.Abs(p.Y - box.Bottom));
        var edge = RectHandle.None;
        if (x <= (y <= 8 ? 8 : 5)) edge |= p.X <= box.Center.X ? RectHandle.Left : RectHandle.Right;
        if (y <= (x <= 8 ? 8 : 5)) edge |= p.Y <= box.Center.Y ? RectHandle.Top : RectHandle.Bottom;
        return edge;
    }

    private static Cursor EdgeCursor(RectHandle edge) => edge switch
    {
        RectHandle.Left or RectHandle.Right => Horizontal,
        RectHandle.Top or RectHandle.Bottom => Vertical,
        RectHandle.Left | RectHandle.Top or RectHandle.Right | RectHandle.Bottom => DiagonalLeft,
        _ => DiagonalRight
    };

    private void BeginTransform(Gesture mode)
    {
        _gesture = mode;
        _starts.Clear();
        _baseHeights.Clear();
        foreach (var platform in _selection)
        {
            _starts[platform] = BoundsOf(platform);
            if (platform is TrapezoidElement slope) _baseHeights[slope] = slope.BaseHeight;
        }
        _original = Combined(_starts.Values);
    }

    private void Transform(MovesEditorViewModel vm, Point screen, KeyModifiers mods)
    {
        bool shift = mods.HasFlag(KeyModifiers.Shift);
        bool alt = mods.HasFlag(KeyModifiers.Alt);
        bool ctrl = (mods & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
        double step = ctrl && _baseHeights.Count == 0 ? 10 : 1;
        Point drag = (screen - _press) / _scale;
        double dx = Math.Round(drag.X / step) * step, dy = Math.Round(drag.Y / step) * step;

        double SnapY(double y) => vm.FloorEnabled && !alt && !ctrl && Math.Abs(y * _scale) <= 6 ? 0 : y;

        if (_gesture == Gesture.Base && SelectedTrapezoid is { } selected)
        {
            double start = _baseHeights[selected];
            selected.BaseHeight = Math.Max(1, start + dy);
            selected.Height = _original.Height + selected.BaseHeight - start;
            return;
        }

        if (_gesture == Gesture.Move)
        {
            if (shift && Math.Abs(dx) >= Math.Abs(dy)) dy = 0;
            else
            {
                if (shift) dx = 0;
                if (dy != 0) dy = SnapY(_original.Bottom + dy) - _original.Bottom;
            }
            foreach (var (p, r) in _starts) SetRect(p, new Rect(r.X + dx, r.Y + dy, r.Width, r.Height));
            return;
        }

        var box = _original;
        bool left = _edge.HasFlag(RectHandle.Left), top = _edge.HasFlag(RectHandle.Top);
        bool horizontal = left || _edge.HasFlag(RectHandle.Right), vertical = top || _edge.HasFlag(RectHandle.Bottom);
        if (vertical && dy != 0) dy = SnapY((top ? box.Top : box.Bottom) + dy) - (top ? box.Top : box.Bottom);
        double sx = horizontal ? Math.Max(1, box.Width + (left ? -dx : dx) * (alt ? 2 : 1)) / box.Width : 1;
        double sy = vertical ? Math.Max(1, box.Height + (top ? -dy : dy) * (alt ? 2 : 1)) / box.Height : 1;
        if (shift) sx = sy = !vertical ? sx : !horizontal ? sy : Math.Max(sx, sy);
        var anchor = new Point(alt || !horizontal ? box.Center.X : left ? box.Right : box.Left,
            alt || !vertical ? box.Center.Y : top ? box.Bottom : box.Top);
        foreach (var (p, r) in _starts)
        {
            if (p is TrapezoidElement slope)
            {
                SetRect(slope, r);
                slope.BaseHeight = _baseHeights[slope];
                double factor = Math.Abs(sx - 1) > Math.Abs(sy - 1) ? sx : sy;
                slope.ScaleAround(anchor, ctrl ? sx : factor, ctrl ? sy : factor);
                slope.ApplyIntegerLock();
                slope.Width = Math.Max(2, slope.Width);
                slope.BaseHeight = Math.Max(1, Math.Round(slope.BaseHeight));
                if (!ctrl) slope.ApplySlopeAngle();
                else slope.Height = Math.Max(slope.Height, slope.BaseHeight + 1);
                continue;
            }
            p.X = Math.Round(anchor.X + (r.X - anchor.X) * sx);
            p.Y = Math.Round(anchor.Y + (r.Y - anchor.Y) * sy);
            p.Width = Math.Max(1, Math.Round(r.Width * sx));
            p.Height = Math.Max(1, Math.Round(r.Height * sy));
        }
    }

    private void ShowMenu(MovesEditorViewModel vm, Point p)
    {
        var hit = HitPlatform(vm, p);
        if (hit != null && !_selection.Contains(hit)) Select([hit]);
        var menu = new ContextMenu();
        void Item(string label, string tip, Action action)
        {
            var item = new MenuItem { Header = label };
            ToolTip.SetTip(item, tip);
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        var here = World(p);
        Item("Add Platform Here", "Place the Platform here.", () => AddRects([new Rect(here, new Size(150, 115))]));
        Item("Add Trapezoid Here", "Place the Slope here.", () => AddTrapezoid(here));
        Item("Add Area Here", "Place the Area here.", () => AddArea(here));
        if (vm.CustomSpawn)
            Item("Move Spawn Here", "Start the Runner here.", () => vm.ChangeSpawn(new Point(Math.Round(here.X), Math.Round(here.Y))));
        if (HasSelection)
        {
            Item("Duplicate", "Duplicate the selected (Ctrl+D).", DuplicatePlatform);
            Item("Copy", "Copy the selected objects (Ctrl+C).", CopyPlatforms);
            Item("Delete", "Remove the selected objects (Delete).", () => RemovePlatform());
        }
        if (_clipboard.Length > 0) Item("Paste", "Place copied objects in the center (Ctrl+V).", PastePlatforms);
        Item("Fit View", "Fit everything in a View (A).", FitView);
        menu.Open(this);
    }
}
