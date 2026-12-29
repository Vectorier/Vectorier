using System;
using System.Linq;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Vectorier.Controls.Scene;
using Vectorier.Models.Scene;
using Vectorier.Services.Assets;
using Vectorier.ViewModels.Editor;

namespace Vectorier.Controls;

public sealed partial class MovesPreview : Control
{
    private enum Gesture { None, Pan, Zoom, Move, Resize, Base, Spawn, Marquee, Limit }
    private Gesture _gesture;
    private IPointer? _pointer;
    private Point _press, _last, _spawn;
    private bool _additive, _right, _space, _dragged;
    private SceneElement? _toggle;

    private static readonly IBrush GhostBrush = Brush.Parse("#8077828D");
    public bool ShowNodes { get; set; }
    public bool IsDragging => _pointer != null;
    public bool ConsumedSpacePan { get; private set; }
    public bool SpacePanHeld
    {
        get => _space;
        set
        {
            if (value && !_space) ConsumedSpacePan = false;
            _space = value;
            if (!IsDragging) UpdateHoverCursor();
        }
    }

    public MovesPreview()
    {
        AddHandler(PointerTouchPadGestureMagnifyEvent, (_, e) =>
        {
            ZoomAt(e.GetPosition(this), TouchpadInput.MagnifyFactor(e));
            e.Handled = true;
        });
    }

    public override void Render(DrawingContext context)
    {
        if (Bounds.Width < 24 || Bounds.Height < 24) return;
        MovesPlatformRenderer.DrawBackground(context, Bounds.Size);
        _handles.Clear();
        _limits.Clear();
        if (DataContext is not MovesEditorViewModel vm || vm.Document == null) return;
        var model = vm.Game.Character ?? (vm.HasPose ? vm.Model?.Placed.Object : null);
        UpdateCamera(vm, model?.CenterOfMassNode.Start);
        if (model != null)
        {
            if (!vm.Playing && !EditingCondition && Tool == PreviewTool.Motion) DrawPath(context, vm);
            if (!vm.Playing && !EditingCondition && vm.ShowPrediction && vm.Prediction != null && !DraggingItem)
                context.DrawGeometry(GhostBrush, null, vm.Model!.Ghost.Draw(Screen, _scale, out _));
            context.DrawGeometry(Brushes.Black, null, ModelView.Draw(model, Screen, _scale, out _));
        }

        DrawPlatforms(context, vm);
        bool editable = !vm.Playing && !vm.Previewing && !HasSelection && vm.PreviewName == vm.Move?.Name.LocalName;
        if (model != null && (editable || Tool == PreviewTool.Detectors && !EditingCondition))
            DrawTools(context, vm, Screen, _scale, editable);
        if (vm.CustomSpawn && !vm.Playing)
        {
            var spawn = _gesture == Gesture.Spawn ? _spawn : vm.SpawnPosition;
            SceneRenderer.DrawMarker(context, new Matrix(_scale, 0, 0, _scale, Origin.X, Origin.Y), spawn, Colors.Red);
            var rect = ScreenRect(new Rect(spawn.X - 50, spawn.Y - 50, 100, 100));
            if (new Rect(Bounds.Size).Contains(rect.Center) && Tool != PreviewTool.Pose)
                DrawLabel(context, "Spawn", rect);
        }
        if (EditingCondition) DrawLimits(context, vm);
    }

    private Point Screen(Vector3 p) => Origin + new Point(p.X, p.Y) * _scale;
    private Point World(Point point) => (point - Origin) / _scale;

    private bool HitSpawn(MovesEditorViewModel vm, Point point)
    {
        if (!vm.CustomSpawn) return false;
        var delta = point - (Origin + vm.SpawnPosition * _scale);
        return Math.Max(Math.Abs(delta.X), Math.Abs(delta.Y)) <= Math.Max(9, 50 * _scale)
            && Math.Abs(Math.Abs(delta.X) - Math.Abs(delta.Y)) <= Math.Max(9, 16 * _scale);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        // Avalonia may have captured this pointer before dispatching the press.
        if (IsDragging || DataContext is not MovesEditorViewModel vm) return;
        Focus();
        var buttons = e.GetCurrentPoint(this).Properties;
        _press = _last = e.GetPosition(this);
        _dragged = false;
        _toggle = null;
        _right = buttons.IsRightButtonPressed;
        _additive = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta | KeyModifiers.Shift)) != 0;
        if (_right || buttons.IsMiddleButtonPressed || SpacePanHeld || vm.Playing || vm.Previewing)
        {
            _gesture = _right && e.KeyModifiers.HasFlag(KeyModifiers.Alt) ? Gesture.Zoom : Gesture.Pan;
            if (SpacePanHeld) ConsumedSpacePan = true;
            if (_gesture == Gesture.Zoom) Cursor = SceneView.ZoomCursor;
            else if (!buttons.IsMiddleButtonPressed) Cursor = SceneView.HandCursor;
        }
        else if (buttons.IsLeftButtonPressed) BeginEdit(e, vm);
        else return;

        if (_held != Handle.None) Cursor = Grab;
        if (_gesture is Gesture.Move or Gesture.Spawn) Cursor = Moving;
        if (_gesture == Gesture.Base) Cursor = Vertical;
        if (_gesture == Gesture.Resize) Cursor = EdgeCursor(_edge);
        _pointer = e.Pointer;
        e.Pointer.Capture(this);
        e.Handled = true;
        ToolTip.SetIsOpen(this, false);
    }

    private void BeginEdit(PointerPressedEventArgs e, MovesEditorViewModel vm)
    {
        if (BeginLimit(vm)) return;
        if (AtBase(_press)) { BeginTransform(Gesture.Base); return; }
        _edge = EdgeAt(_press);
        if (_edge != RectHandle.None) BeginTransform(Gesture.Resize);
        else if (HitSpawn(vm, _press))
        {
            Deselect();
            _gesture = Gesture.Spawn;
            _spawn = vm.SpawnPosition;
        }
        else if (!HasSelection && BeginHandle(e, vm)) return;
        else if (HitPlatform(vm, _press, e.ClickCount) is { } hit)
        {
            if (_additive && !_selection.Contains(hit)) Select(_selection.Append(hit).ToArray());
            else if (!_selection.Contains(hit)) Select([hit]);
            else if (_additive) _toggle = hit;
            BeginTransform(Gesture.Move);
        }
        else if (_selection.Count > 1 && SelectionRect.Contains(_press)) BeginTransform(Gesture.Move);
        else _gesture = Gesture.Marquee;
    }

    private void UpdateHoverCursor()
    {
        if (SpacePanHeld) Cursor = SceneView.HandCursor;
        else if (IsPointerOver && DataContext is MovesEditorViewModel vm) Hover(vm, _last);
        else Cursor = null;
    }

    private void Hover(MovesEditorViewModel vm, Point point)
    {
        const string navigation = "Middle or right drag to pan. Scroll to zoom.";
        string hint = navigation;
        if (SpacePanHeld || vm.Playing || vm.Previewing) Cursor = SceneView.HandCursor;
        else if (AtBase(point))
        {
            Cursor = Vertical;
            hint = "Drag to change the base height without changing the slope.";
        }
        else if (LimitAt(point) is { } limit)
        {
            Cursor = limit.Vertical ? Vertical : Horizontal;
            hint = $"Drag to set the {(limit.Key == "Min" ? "minimum" : "maximum")}. Hold Shift for tenths.";
        }
        else
        {
            var edge = EdgeAt(point);
            if (edge != RectHandle.None)
            {
                Cursor = EdgeCursor(edge);
                hint = SelectedTrapezoid != null ? "Drag to keep the slope angle. Hold Ctrl to resize freely."
                    : "Drag to resize. Shift keeps proportions. Alt resizes from the center.";
            }
            else if (HitSpawn(vm, point))
            {
                Cursor = Moving;
                hint = "Drag the red X to set the starting point for Play with Controls.";
            }
            else if (!HasSelection && _handles.Exists(h => h.Hit.Contains(point)))
                Cursor = Grab;
            else if (HitPlatform(vm, point) != null || _selection.Count > 1 && SelectionRect.Contains(point))
            {
                Cursor = Moving;
                hint = "Drag to move. Shift-click to select several. Drag an edge to resize.";
            }
            else
            {
                Cursor = null;
                if (HasSelection) hint = "Click to deselect. " + navigation;
            }
        }
        hint = ToolHint(point) ?? hint;
        if (!Equals(ToolTip.GetTip(this), hint)) ToolTip.SetTip(this, hint);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (DataContext is not MovesEditorViewModel vm) return;
        var point = e.GetPosition(this);
        if (!IsDragging)
        {
            _last = point;
            Hover(vm, point);
            return;
        }
        if (_pointer != e.Pointer) return;
        e.Handled = true;
        _dragged |= RectEx.Box(point, _press) is { Width: >= 4 } or { Height: >= 4 };
        var delta = point - _last;
        _last = point;
        if (_gesture is Gesture.Pan or Gesture.Zoom)
        {
            double speed = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 3 : 1;
            if (_gesture == Gesture.Pan)
            {
                Cursor = SceneView.HandCursor;
                Pan(delta * speed);
            }
            else ZoomAt(_press, Math.Exp(ZoomDistance(delta) * .005 * speed));
            return;
        }
        if (vm.Playing || vm.Previewing) return;
        if (_gesture == Gesture.Limit) { MoveLimit(point, e.KeyModifiers); return; }
        if (_held != Handle.None) { MoveHandle(e.KeyModifiers.HasFlag(KeyModifiers.Shift)); return; }
        if (!_dragged && _gesture == Gesture.Move) return;
        if (_gesture is Gesture.Move or Gesture.Resize or Gesture.Base) Transform(vm, point, e.KeyModifiers);
        else if (_gesture == Gesture.Spawn)
        {
            var p = vm.SpawnPosition + (point - _press) / _scale;
            _spawn = new Point(Math.Round(p.X), Math.Round(p.Y));
        }
        RedrawScene();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (_pointer != e.Pointer) return;
        if (_last != e.GetPosition(this)) OnPointerMoved(e);
        e.Handled = true;
        var vm = DataContext as MovesEditorViewModel;
        bool menu = _right && _gesture == Gesture.Pan && !_space && !_dragged;
        if (vm is { Playing: false, Previewing: false })
        {
            if (_gesture is Gesture.Move or Gesture.Resize or Gesture.Base)
            {
                var changes = _starts
                    .Select(pair => (pair.Key, (Rect?)pair.Value, (Rect?)BoundsOf(pair.Key))).ToArray();
                _starts.Clear();
                if (_dragged || changes.Any(c => c.Item2 != c.Item3)) vm.ChangePlatforms(changes, _baseHeights);
                _baseHeights.Clear();
                if (!_dragged && _gesture == Gesture.Move)
                {
                    if (_toggle != null) Select(_selection.Where(p => p != _toggle).ToArray());
                    else if (!_additive && _selection.Count > 1) Select(HitPlatform(vm, _press) is { } hit ? [hit] : []);
                }
            }
            else if (_gesture == Gesture.Spawn && _spawn != vm.SpawnPosition)
            {
                vm.ChangeSpawn(_spawn);
                KeepSpawnInView(_spawn);
            }
            else if (_gesture == Gesture.Marquee)
            {
                var box = RectEx.Box(_press, _last);
                var hits = vm.Platforms.Where(p => ScreenRect(BoundsOf(p)).Intersects(box));
                Select(_additive ? _selection.Union(hits).ToArray() : hits);
            }
            else if (_gesture == Gesture.Pan && !_dragged && e.InitialPressMouseButton == MouseButton.Middle
                     && HitPlatform(vm, _press) is { } platform) Select([platform]);
            else if (_gesture == Gesture.Limit) CommitLimit(vm);
            else if (_held != Handle.None) CommitHandle();
        }
        CancelDrag();
        if (menu && vm is { Ready: true, Playing: false, Previewing: false }) ShowMenu(vm, _press);
    }

    public void CancelDrag()
    {
        if (_pointer is not { } pointer) return;
        _pointer = null;
        _limit = null;
        _gesture = Gesture.None;
        _toggle = null;
        foreach (var (platform, rect) in _starts) SetRect(platform, rect);
        foreach (var (slope, height) in _baseHeights) slope.BaseHeight = height;
        _baseHeights.Clear();
        _starts.Clear();
        ReleaseHandle();
        if (pointer.Captured == this) pointer.Capture(null);
        UpdateHoverCursor();
        RedrawScene();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        CancelDrag();
        base.OnPointerCaptureLost(e);
    }
}
