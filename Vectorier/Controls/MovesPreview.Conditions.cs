using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Vectorier.Models.Scene;
using Vectorier.Services.MoveVisualizer;
using Vectorier.ViewModels.Editor;

namespace Vectorier.Controls;

public sealed partial class MovesPreview
{
    private sealed record Limit(XElement Condition, string Key, double Value, bool Vertical, double Step, Rect Tag, Rect Grip);
    private readonly List<Limit> _limits = [];
    private Limit? _limit;
    private double _dragValue;
    private static readonly IBrush MinBrush = Brush.Parse("#006C73"), MaxBrush = Brush.Parse("#963E12");
    private static readonly Pen Guide = new(Brushes.SlateGray, 1.5, DashStyle.Dash);

    public bool HasConditionPlatform => _selection.Count == 1 && _selection.First() is PlatformElement or TrapezoidElement;
    public bool EditingCondition => HasConditionPlatform &&
        DataContext is MovesEditorViewModel { Playing: false, Previewing: false, Selected.Parent: { } parent } &&
        MovesDocument.IsReaction(parent);

    private static bool IsSpeed(XElement node) => node.Name.LocalName is "VelosityX" or "VelosityY";

    // A speed of 10 should be as easy to grab as a platform edge 100 units away.
    private static double RulerScale(XElement node) => IsSpeed(node) ? 10 : 1;

    private static bool IsSize(XElement node) => node.Name.LocalName is "Width" or "Height";

    private (Point Corner, bool Vertical, int Direction, int Side) Axis(MovesEditorViewModel vm)
    {
        var node = vm.Selected;
        int sign = DebugState(vm).Facing;
        int index = Math.Clamp(MovesDocument.Number(node, "Corner"), 0, 3);
        if (sign < 0) index ^= 1;
        if (node.Name == "Height" && SelectedTrapezoid != null) index = sign < 0 ? 1 : 0;
        var corner = _selection.First().GetLocalCorners()[index];
        int x = index is 0 or 3 ? 1 : -1, y = index < 2 ? 1 : -1;
        bool vertical = node.Name.LocalName is "Height" or "DeltaY" or "VelosityY";
        // Only dimensions run into the platform. Signed distances follow the runner or point down.
        int direction = IsSize(node) ? (vertical ? y : x) : vertical ? 1 : sign;
        return (corner, vertical, direction, vertical ? -x : -y);
    }

    public void FrameCondition()
    {
        if (!EditingCondition || DataContext is not MovesEditorViewModel vm) return;
        var (corner, vertical, direction, _) = Axis(vm);
        var bounds = BoundsOf(_selection.First());
        foreach (string key in new[] { "Min", "Max" })
        {
            double distance = direction * LimitValue(key) * RulerScale(vm.Selected);
            var point = corner + (vertical ? new Point(0, distance) : new Point(distance, 0));
            bounds = bounds.Union(new Rect(point, new Size(1, 1)));
        }
        _manual = true;
        _center = bounds.Center;
        _scale = Math.Clamp(Math.Min(Math.Max(20, Bounds.Width - 270) / bounds.Width,
            Math.Max(20, Bounds.Height - 190) / bounds.Height), .005, 4);
        RedrawScene();
    }

    private double ContactHeight(MovesEditorViewModel vm)
    {
        if (SelectedTrapezoid is not { } slope) return _selection.First().Height;
        // TrapezoidRunner measures the side the runner approaches.
        return (DebugState(vm).Facing > 0) == (slope.TrapezoidType == 1) ? slope.BaseHeight : slope.Height;
    }

    public double LimitValue(string key)
    {
        if (!HasConditionPlatform || DataContext is not MovesEditorViewModel vm) return 0;
        if (_limit?.Key == key && _limit.Condition == vm.Selected) return _dragValue;
        var node = vm.Selected;
        if (node.Attribute(key) != null) return Read(node, key);
        var r = BoundsOf(_selection.First());
        if (key == "Min") return IsSize(node) || node.Attribute("Max") == null ? 0 : Math.Min(0, Read(node, "Max") - 25);
        double sample = node.Name.LocalName switch { "Width" => r.Width, "Height" => ContactHeight(vm), _ => IsSpeed(node) ? 15 : 50 };
        return Math.Max(sample, Read(node, "Min") + 25);
    }

    private void DrawLimits(DrawingContext context, MovesEditorViewModel vm)
    {
        var (corner, vertical, direction, side) = Axis(vm);
        var node = vm.Selected;
        var zero = Origin + corner * _scale;
        Point Offset(double along, double across) => vertical ? new Point(across * side, along) : new Point(along, across * side);
        var axis = zero + Offset(0, 26);
        double step = _scale * direction * RulerScale(node);
        double min = LimitValue("Min"), max = LimitValue("Max");
        bool Set(string key) => node.Attribute(key) != null || _limit?.Key == key;
        context.DrawLine(Guide, zero, axis);
        context.DrawLine(Guide, axis + Offset(Math.Min(0, Math.Min(min, max)) * step, 0),
            axis + Offset(Math.Max(0, Math.Max(min, max)) * step, 0));
        if (Set("Min") || Set("Max"))
            context.DrawLine(new Pen(min > max ? Brushes.Firebrick : Set("Min") ? MinBrush : MaxBrush, 3),
                Set("Min") ? axis + Offset(min * step, 0) : axis, Set("Max") ? axis + Offset(max * step, 0) : axis);
        context.DrawEllipse(Brushes.White, GripOutline, axis, 4, 4);

        (Rect Tag, FormattedText Text, IBrush Brush) Mark(string key, double value, IBrush brush, int lane)
        {
            bool set = Set(key);
            var grip = axis + Offset(value * step, 0);
            var text = new FormattedText(set ? $"{key}  {value:0.##}" : $"+ {key}", CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight, Play, 13, Brushes.White);
            double width = text.Width + 16;
            var center = grip + Offset(0, vertical ? width / 2 + 16 + lane * 94 : 27 + lane * 29);
            var tag = new Rect(Math.Clamp(center.X - width / 2, 4, Math.Max(4, Bounds.Width - width - 4)),
                Math.Clamp(center.Y - 12, 4, Math.Max(4, Bounds.Height - 28)), width, 24);
            if (lane == 1 && _limits[0].Tag.Inflate(2).Intersects(tag))
            {
                var other = _limits[0].Tag;
                tag = new Rect(tag.X, other.Bottom + 30 < Bounds.Height ? other.Bottom + 4 : other.Top - 28, width, 24);
            }
            context.DrawLine(set ? new Pen(brush, 1.5) : Guide, grip, tag.Center);
            context.DrawEllipse(set ? brush : Brushes.White, new Pen(brush, 2), grip, 5, 5);
            _limits.Add(new Limit(node, key, value, vertical, step, tag, new Rect(grip - new Point(10, 10), new Size(20, 20))));
            return (tag, text, set ? brush : MarkerLabel);
        }
        void Label((Rect Tag, FormattedText Text, IBrush Brush) mark)
        {
            var (tag, text, brush) = mark;
            context.DrawRectangle(brush, null, tag, 4, 4);
            context.DrawText(text, tag.Position + new Point(8, (tag.Height - text.Height) / 2));
        }
        var lower = Mark("Min", min, MinBrush, 0);
        var upper = Mark("Max", max, MaxBrush, 1);
        Label(lower);
        Label(upper);
        if (_gesture == Gesture.Resize) return;
        string label;
        double sample;
        if (IsSize(node))
        {
            label = node.Name.LocalName;
            sample = vertical ? ContactHeight(vm) : _selection.First().Width;
        }
        else if (IsSpeed(node) && DebugState(vm).Speed is { } speed)
        {
            label = vertical ? "Vertical speed" : "Horizontal speed";
            sample = vertical ? speed.Y : speed.X;
            var point = axis + Offset(sample * step, 0);
            context.DrawEllipse(GripOutline.Brush, new Pen(Brushes.White, 1), point, 4, 4);
        }
        else return;

        bool valid = (!Set("Min") || sample >= min) && (!Set("Max") || sample <= max);
        DrawLabel(context, $"{label}  {sample:0.##}  ·  {(valid ? "In range" : "Out of range")}",
            new Rect(SelectionRect.Center + new Point(0, 19), new Size(1, 1)));
    }

    private Limit? LimitAt(Point point) => EditingCondition
        ? _limits.FindLast(l => l.Tag.Contains(point)) ?? _limits.FindLast(l => l.Grip.Contains(point))
        : null;

    private bool BeginLimit(MovesEditorViewModel vm)
    {
        if (LimitAt(_press) is not { } limit || limit.Condition != vm.Selected) return false;
        _gesture = Gesture.Limit;
        _limit = limit;
        _dragValue = limit.Value;
        Cursor = limit.Vertical ? Vertical : Horizontal;
        return true;
    }

    private void MoveLimit(Point point, KeyModifiers modifiers)
    {
        if (_limit is not { } limit) return;
        var delta = point - _press;
        double change = (limit.Vertical ? delta.Y : delta.X) / limit.Step;
        double value = limit.Value + Math.Round(change, IsSpeed(limit.Condition) || modifiers.HasFlag(KeyModifiers.Shift) ? 1 : 0);
        var node = limit.Condition;
        if (limit.Key == "Max" && node.Attribute("Min") != null) value = Math.Max(value, Read(node, "Min"));
        if (limit.Key == "Min" && node.Attribute("Max") != null) value = Math.Min(value, Read(node, "Max"));
        _dragValue = IsSize(node) ? Math.Max(0, value) : value;
        RedrawScene();
    }

    private void CommitLimit(MovesEditorViewModel vm)
    {
        if (_limit is not { } limit || limit.Condition != vm.Selected || !EditingCondition) return;
        if (limit.Value != _dragValue || limit.Condition.Attribute(limit.Key) == null)
            vm.SetValues(limit.Condition, (limit.Key, _dragValue));
    }
}
