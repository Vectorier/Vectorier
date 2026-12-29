using System;
using System.Collections.Generic;
using System.Globalization;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Vectorier.ViewModels.Editor;

namespace Vectorier.Controls;

public enum PreviewTool { Motion, Detectors, Pose }

public sealed partial class MovesPreview
{
    private enum Handle { None, Velocity, Gravity, Horizontal, Vertical }
    private readonly List<(Rect Hit, Handle Kind, int Sign)> _handles = new();
    private static readonly IBrush Blue = Brush.Parse("#1268BE"), Purple = Brush.Parse("#8344AB");
    private static readonly Typeface Play = new(new FontFamily("avares://Vectorier.Core/Assets/Game/Fonts#Play"));
    private static readonly Cursor Grab = new(StandardCursorType.Hand);
    private Handle _held;
    private XElement? _target;
    private Point _down, _handleOrigin;
    private double _vx, _vy, _gravity, _horizontal, _vertical, _unit, _gravityStep, _velocityStep;
    private double _initial, _initialY;
    private int _sign;

    public PreviewTool Tool { get; set; }

    private static double Read(XElement node, string name) =>
        double.TryParse((string?)node.Attribute(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
        && double.IsFinite(value) ? value : 0;

    private void DrawTools(DrawingContext c, MovesEditorViewModel vm, Func<System.Numerics.Vector3, Point> screen, double scale, bool editable)
    {
        _handles.Clear();
        var name = vm.Playing ? vm.Game.MoveName : vm.PreviewName;
        if (Tool == PreviewTool.Pose || name == null || vm.Document.Moves.Element(name) is not { } move ||
            Bounds.Height < 80 || Bounds.Width < 150) return;
        var model = vm.Game.Character ?? vm.Model!.Placed.Object;
        if (_held == Handle.None)
        {
            _vx = Read(move, "VelocityX");
            _vy = Read(move, "VelocityY");
            _gravity = Read(move, "Gravity");
            _horizontal = Read(move, "DeltaDetectorH");
            _vertical = Read(move, "DeltaDetectorV");
            _unit = scale;
            _gravityStep = Math.Min(16, Bounds.Height / 26);
            _velocityStep = Math.Min(4, Bounds.Width / Math.Max(180, Math.Abs(_vx) * 2.4));
        }

        void Grip(Point p, Handle kind, IBrush brush, int sign = 1)
        {
            if (!editable) return;
            c.DrawEllipse(brush, new Pen(Brushes.White, 2), p, _held == kind ? 8 : 6, _held == kind ? 8 : 6);
            _handles.Add((new Rect(p.X - 11, p.Y - 11, 22, 22), kind, sign));
        }

        Rect? detectorLabel = null;
        void Tag(string label, Point at, Handle kind, IBrush brush)
        {
            var text = new FormattedText(label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Play, 13, Brushes.White);
            var box = new Rect(Math.Clamp(at.X, 3, Math.Max(3, Bounds.Width - text.Width - 17)),
                Math.Clamp(at.Y, 3, Math.Max(3, Bounds.Height - 25)), text.Width + 12, 22);
            if (kind == Handle.Horizontal) detectorLabel = box;
            if (kind == Handle.Vertical && detectorLabel is { } h && h.Inflate(3).Intersects(box))
                box = new Rect(box.X, h.Top >= 28 ? h.Top - 25 : h.Bottom + 3, box.Width, box.Height);
            c.FillRectangle(brush, box, 3);
            c.DrawText(text, box.Position + new Point(6, (box.Height - text.Height) / 2));
            if (editable) _handles.Add((box, kind, 1));
        }

        if (Tool == PreviewTool.Detectors)
        {
            var h = screen(model.DetectorHorizontalNode.Start);
            var v = screen(model.DetectorVerticalNode.Start);
            var dx = new Point(_horizontal * scale, 0);
            var dy = new Point(0, _vertical * scale);
            c.DrawLine(new Pen(Blue, 3), h - dx, h + dx);
            c.DrawLine(new Pen(Purple, 3), v - dy, v + dy);
            Grip(h + dx, Handle.Horizontal, Blue);
            Grip(h - dx, Handle.Horizontal, Blue, -1);
            Grip(v + dy, Handle.Vertical, Purple);
            Grip(v - dy, Handle.Vertical, Purple, -1);
            if (h.Y >= 0 && h.Y <= Bounds.Height && h.X + Math.Abs(dx.X) >= 0 && h.X - Math.Abs(dx.X) <= Bounds.Width)
                Tag($"DetectorH  ±{_horizontal:0.#}", h + dx + new Point(12, 4), Handle.Horizontal, Blue);
            if (v.X >= 0 && v.X <= Bounds.Width && v.Y + Math.Abs(dy.Y) >= 0 && v.Y - Math.Abs(dy.Y) <= Bounds.Height)
                Tag($"DetectorV  ±{_vertical:0.#}", v + new Point(14, -34), Handle.Vertical, Purple);
            return;
        }

        var origin = _held == Handle.Velocity ? _handleOrigin : screen(model.CenterOfMassNode.Start);
        if (!new Rect(Bounds.Size).Contains(origin) && _held == Handle.None) return;
        var pen = new Pen(Blue, 2.5);
        var tip = new Point(Math.Clamp(origin.X + _vx * _velocityStep, 10, Bounds.Width - 10),
            Math.Clamp(origin.Y + _vy * _velocityStep, 12, Bounds.Height - 12));
        c.DrawLine(pen, origin, tip);
        c.DrawEllipse(Brushes.White, pen, origin, 4, 4);
        Grip(tip, Handle.Velocity, Blue);
        double zero = Bounds.Height * .43;
        double gx = Bounds.Width - 28;
        double gy = Math.Clamp(zero + _gravity * _gravityStep, 16, Bounds.Height - 16);
        var offset = tip.X > Bounds.Width - 235 && tip.X >= 160 ? new Point(-145, -35) : new Point(10, -30);
        if (tip.X + offset.X + 100 > gx - 108 && Math.Abs(tip.Y + offset.Y + 11 - gy) < 26)
            offset = new Point(offset.X, gy < Bounds.Height / 2 ? 12 : -48);
        Tag($"Speed   {_vx:0.#}, {_vy:0.#}", tip + offset, Handle.Velocity, Blue);

        c.DrawLine(new Pen(Brushes.SlateGray, 1), new(gx, 23), new(gx, Bounds.Height - 23));
        c.DrawLine(new Pen(Purple, 2), new(gx - 9, zero), new(gx + 9, zero));
        c.DrawLine(new Pen(Purple, 3), new(gx, zero), new(gx, gy));
        Grip(new Point(gx, gy), Handle.Gravity, Purple);
        Tag($"Gravity   {_gravity:0.##}", new Point(gx - 108, gy - 11), Handle.Gravity, Purple);
    }

    private string? ToolHint(Point point)
    {
        if (ShowNodes && DataContext is MovesEditorViewModel vm)
        {
            var model = vm.Game.Character ?? (vm.HasPose ? vm.Model?.Placed.Object : null);
            if (model != null)
            {
                string? closest = null;
                double distance = 36;
                foreach (var node in model.NodesAll)
                {
                    if (ImportantNodesOnly && !node.IsImportant) continue;
                    var delta = Screen(node.Start) - point;
                    double squared = delta.X * delta.X + delta.Y * delta.Y;
                    if (squared >= distance) continue;
                    distance = squared;
                    closest = node.Name;
                }
                if (closest != null) return closest switch
                {
                    "COM" => "Center of mass (COM)",
                    "Camera" => "Camera tracking point",
                    _ => closest
                };
            }
        }
        return _handles.FindLast(h => h.Hit.Contains(point)).Kind switch
        {
            Handle.Velocity => "Drag to set speed and direction. Hold Shift to snap to steps of 5.",
            Handle.Gravity => "Drag down for more gravity or up for less. Hold Shift to snap to steps of 0.5.",
            Handle.Horizontal => "Drag left or right to change DetectorH. Hold Shift to snap to steps of 5.",
            Handle.Vertical => "Drag up or down to change DetectorV. Hold Shift to snap to steps of 5.",
            _ => null
        };
    }

    private bool BeginHandle(PointerPressedEventArgs e, MovesEditorViewModel vm)
    {
        _down = e.GetPosition(this);
        var handle = _handles.FindLast(h => h.Hit.Contains(_down));
        if (handle.Kind == Handle.None) return false;
        _held = handle.Kind;
        _sign = handle.Sign;
        _target = vm.Move;
        _handleOrigin = Screen(vm.Model!.Placed.Object.CenterOfMassNode.Start);
        _initial = _held switch
        {
            Handle.Horizontal => _horizontal, Handle.Vertical => _vertical,
            Handle.Gravity => _gravity, _ => _vx
        };
        _initialY = _vy;
        e.Pointer.Capture(this);
        e.Handled = true;
        return true;
    }

    internal void MoveHandle(bool snap)
    {
        if (_held == Handle.None) return;
        var delta = _last - _down;

        // Snap the value itself so a fractional starting value can still land on zero.
        double Value(double start, double change, bool gravity = false)
        {
            if (!snap) return start + Math.Round(change, gravity ? 1 : 0);
            double step = gravity ? 0.5 : 5;
            double value = Math.Round((start + change) / step, MidpointRounding.AwayFromZero) * step;
            return value == 0 ? 0 : value;
        }

        switch (_held)
        {
            case Handle.Velocity:
                _vx = Value(_initial, delta.X / _velocityStep);
                _vy = Value(_initialY, delta.Y / _velocityStep);
                break;
            case Handle.Gravity: _gravity = Value(_initial, delta.Y / _gravityStep, gravity: true); break;
            case Handle.Horizontal: _horizontal = Math.Abs(Value(_initial, delta.X * _sign / _unit)); break;
            case Handle.Vertical: _vertical = Math.Abs(Value(_initial, delta.Y * _sign / _unit)); break;
        }
        if (_held is Handle.Gravity or Handle.Velocity && DataContext is MovesEditorViewModel vm)
            vm.Scrubber?.Apply(vm.Frame, new System.Numerics.Vector3((float)_vx, (float)_vy, 0), (float)_gravity);
        RedrawScene();
    }

    internal void PreviewNumber(XElement node, string name, double value)
    {
        if (DataContext is not MovesEditorViewModel vm || vm.Move != node || !vm.HasPose || IsDragging) return;
        var kind = name switch
        {
            "VelocityX" or "VelocityY" => Handle.Velocity,
            "Gravity" => Handle.Gravity,
            "DeltaDetectorH" => Handle.Horizontal,
            "DeltaDetectorV" => Handle.Vertical,
            _ => Handle.None
        };
        if (kind == Handle.None) return;
        if (_held == Handle.None) _handleOrigin = Screen(vm.Model!.Placed.Object.CenterOfMassNode.Start);
        _held = kind;
        _vx = name == "VelocityX" ? value : Read(node, "VelocityX");
        _vy = name == "VelocityY" ? value : Read(node, "VelocityY");
        _gravity = name == "Gravity" ? value : Read(node, "Gravity");
        _horizontal = name == "DeltaDetectorH" ? value : Read(node, "DeltaDetectorH");
        _vertical = name == "DeltaDetectorV" ? value : Read(node, "DeltaDetectorV");
        if (kind is Handle.Gravity or Handle.Velocity)
            vm.Scrubber?.Apply(vm.Frame, new System.Numerics.Vector3((float)_vx, (float)_vy, 0), (float)_gravity);
        RedrawScene();
    }

    internal void EndNumberPreview()
    {
        if (IsDragging || _held == Handle.None) return;
        ReleaseHandle();
        RedrawScene();
    }

    private void CommitHandle()
    {
        if (DataContext is not MovesEditorViewModel vm || vm.Move != _target || _target == null) return;
        switch (_held)
        {
            case Handle.Velocity when _vx != _initial || _vy != _initialY:
                vm.SetValues(_target, ("Binding", 1), ("VelocityX", _vx), ("VelocityY", _vy));
                break;
            case Handle.Gravity when _gravity != _initial:
                vm.SetValues(_target, ("Binding", 1), ("Gravity", _gravity));
                break;
            case Handle.Horizontal when _horizontal != _initial:
                vm.SetValues(_target, ("DeltaDetectorH", _horizontal));
                break;
            case Handle.Vertical when _vertical != _initial:
                vm.SetValues(_target, ("DeltaDetectorV", _vertical));
                break;
        }
    }

    private void ReleaseHandle()
    {
        bool restore = _held is Handle.Gravity or Handle.Velocity;
        _held = Handle.None;
        _target = null;
        if (restore && DataContext is MovesEditorViewModel vm) vm.RefreshPose();
    }
}
