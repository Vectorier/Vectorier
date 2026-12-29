using System;
using System.Numerics;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Vectorier.ViewModels.Editor;

namespace Vectorier.Controls;

public sealed partial class MovesPreview
{
    private double _scale = 1;
    private Point _center = new(150, -90);
    private Point Origin => new Rect(Bounds.Size).Center - _center * _scale;
    private string? _framedMove;
    private object? _framedPrediction;
    private bool _manual, _wasPlaying;
    private bool _followCamera;
    internal double? FollowScale => _followCamera ? _scale : null;
    private Size _framedSize;
    private Point _editCenter;
    private double _editScale;
    private bool _editManual;

    public void FitView()
    {
        _followCamera = false;
        FitCamera();
        RedrawScene();
    }

    public void RevealSpawn()
    {
        if (DataContext is not MovesEditorViewModel { CustomSpawn: true } vm) return;
        var point = Origin + vm.SpawnPosition * _scale;
        if (!new Rect(Bounds.Size).Deflate(50 * _scale).Contains(point)) FitView();
        else RedrawScene();
    }

    // Keep the whole X in reach after dropping it against an edge.
    private void KeepSpawnInView(Point spawn)
    {
        var p = Origin + spawn * _scale;
        double x = Math.Min(50 * _scale + 8, Bounds.Width / 2);
        double y = Math.Min(50 * _scale + 34, Bounds.Height / 2);
        var visible = new Point(Math.Clamp(p.X, x, Bounds.Width - x), Math.Clamp(p.Y, y, Bounds.Height - y));
        if (visible != p) Pan(visible - p);
    }

    private void FitCamera()
    {
        if (DataContext is not MovesEditorViewModel vm || Bounds.Width < 30 || Bounds.Height < 30) return;
        _manual = false;
        _framedSize = Bounds.Size;
        _framedMove = vm.Move?.Name.LocalName;
        _framedPrediction = vm.Prediction;
        double left = -120, right = 130, top = -245, bottom = 45;
        if (vm.Scrubber is { } clip)
        {
            var replay = vm.Prediction;
            if (!vm.Model!.TryGetNodeIndex("COM", out int com)) com = 0;
            int count = replay?.Count ?? (vm.Last - vm.First + 1);
            for (int i = 0; i < count; i++)
            {
                var p = replay?.PositionAt(i, com) ?? clip.Position(vm.First + i, "COM");
                left = Math.Min(left, p.X - 140);
                right = Math.Max(right, p.X + 140);
                top = Math.Min(top, p.Y - 160);
                bottom = Math.Max(bottom, p.Y + 140);
            }
        }
        if (vm.CustomSpawn)
        {
            left = Math.Min(left, vm.SpawnPosition.X - 75);
            right = Math.Max(right, vm.SpawnPosition.X + 75);
            top = Math.Min(top, vm.SpawnPosition.Y - 75);
            bottom = Math.Max(bottom, vm.SpawnPosition.Y + 75);
        }
        foreach (var platform in vm.Platforms)
        {
            left = Math.Min(left, platform.X - 45);
            right = Math.Max(right, platform.X + platform.Width + 45);
            top = Math.Min(top, platform.Y - 45);
            bottom = Math.Max(bottom, platform.Y + platform.Height + 45);
        }
        _scale = Math.Clamp(Math.Min(Bounds.Width / (right - left), Bounds.Height / (bottom - top)), .005, 2);
        _center = new Point((left + right) / 2, (top + bottom) / 2);
    }

    public void FrameRunner(double? scale = null)
    {
        if (DataContext is not MovesEditorViewModel vm) return;
        var model = vm.Game.Character ?? vm.Model?.Placed.Object;
        if (model == null) return;
        SetPlayMode(vm.Playing);
        _followCamera = vm.Playing;
        var p = model.CenterOfMassNode.Start;
        _center = new Point(p.X, p.Y);
        _scale = scale ?? Math.Clamp(Math.Min(Bounds.Height / 360, Bounds.Width / 460), .005, 16);
        _manual = false;
        RedrawScene();
    }

    private void SetPlayMode(bool playing)
    {
        if (playing == _wasPlaying) return;
        _wasPlaying = playing;
        _followCamera = false;
        if (playing)
        {
            (_editCenter, _editScale, _editManual) = (_center, _scale, _manual);
            _manual = false;
        }
        else (_center, _scale, _manual) = (_editCenter, _editScale, _editManual);
    }

    private void UpdateCamera(MovesEditorViewModel vm, Vector3? com)
    {
        SetPlayMode(vm.Playing);
        if (_followCamera && vm.Game.Character?.CameraNode?.Node is { } camera)
        {
            _center = new Point(camera.Start.X, camera.Start.Y);
            return;
        }

        bool newPath = !HasSelection && vm.Prediction != null && _framedPrediction != vm.Prediction;
        if (!vm.Playing && !DraggingItem && vm.HasPose &&
            (_framedMove != vm.Move?.Name.LocalName || !_manual && (_framedSize != Bounds.Size || newPath)))
            FitCamera();

        // Leave the camera alone until the runner reaches the edge. Panning takes over immediately.
        if (_manual || com == null || _held != Handle.None || _gesture != Gesture.None) return;
        var runner = Screen(com.Value);
        double dx = Math.Min(Bounds.Width * .25, 115 * _scale);
        double dy = Math.Min(Bounds.Height * .35, 135 * _scale);
        _center += new Point(runner.X - Math.Clamp(runner.X, dx, Bounds.Width - dx),
            runner.Y - Math.Clamp(runner.Y, dy, Bounds.Height - dy)) / _scale;
    }

    private bool DraggingItem => _gesture is Gesture.Move or Gesture.Resize or Gesture.Base or Gesture.Spawn or Gesture.Marquee or Gesture.Limit || _held != Handle.None;

    private bool _zoomUseY;

    // Keep diagonal zoom drags on the same axis until the direction changes noticeably.
    private double ZoomDistance(Point delta)
    {
        double x = Math.Abs(delta.X), y = Math.Abs(delta.Y);
        if (Math.Abs(x - y) > Math.Max(x, y) * .1) _zoomUseY = y > x;
        return Math.Sign(_zoomUseY ? -delta.Y : delta.X) * Math.Sqrt(x * x + y * y);
    }

    private void ZoomAt(Point cursor, double factor)
    {
        if (DraggingItem) return;
        var anchor = World(cursor);
        _scale = Math.Clamp(_scale * factor, .005, 16);
        if (!_followCamera)
        {
            _center += anchor - World(cursor);
            _manual = true;
        }
        RedrawScene();
    }

    private void Pan(Point delta)
    {
        _followCamera = false;
        _manual = true;
        _center -= delta / _scale;
        RedrawScene();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        if (DraggingItem) { e.Handled = true; return; }
        if (!TouchpadInput.IsPinch(e) && TouchpadInput.IsTouchpadScroll(e))
        {
            double speed = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 3 : 1;
            Pan(new Point(e.Delta.X, e.Delta.Y) * (TouchpadInput.PixelsPerUnit * speed));
        }
        else ZoomAt(e.GetPosition(this), TouchpadInput.WheelZoomFactor(e));
        e.Handled = true;
    }

    private static readonly Pen Trail = new(Brush.Parse("#BAF04E23"), 3, lineJoin: PenLineJoin.Round);

    private void DrawPath(DrawingContext context, MovesEditorViewModel vm)
    {
        if (vm.Scrubber is not { } clip || vm.Move == null) return;
        bool editing = _held is Handle.Velocity or Handle.Gravity;
        var velocity = new Vector3((float)_vx, (float)_vy, 0);
        const string pivot = "COM";
        var replay = editing ? null : vm.Prediction;
        if (!vm.Model!.TryGetNodeIndex(pivot, out int node)) return;
        Point At(int i) => Screen(replay != null ? replay.PositionAt(i, node)
            : editing ? clip.Position(i, pivot, velocity, (float)_gravity) : clip.Position(i, pivot));
        int first = replay == null ? vm.First : 0;
        int last = replay == null ? vm.Last : replay.Count - 1;
        if (last <= first) return;

        var path = new StreamGeometry();
        using (var g = path.Open())
        {
            g.BeginFigure(At(first), false);
            for (int i = first + 1; i <= last; i++)
                g.LineTo(At(i));
            g.EndFigure(false);
        }
        context.DrawGeometry(null, Trail, path);
    }
}
