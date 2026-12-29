using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Vectorier.Gameplay.Models;
using Vectorier.Gameplay.Node;
using Vectorier.Gameplay.Rl;
using Vectorier.Services.MoveVisualizer;
using Vectorier.ViewModels.Editor;
using NodeColor = Vectorier.Gameplay.Rl.Color;

namespace Vectorier.Controls;

// Keep the node dots above the handles and the game labels, even while dragging.
public sealed class MovesNodesOverlay : Control
{
    internal MovesPreview? Preview { get; set; }

    public override void Render(DrawingContext context) => Preview?.DrawNodes(context);
}

public sealed partial class MovesPreview
{
    private readonly Dictionary<NodeColor, Pen> _nodePens = new();
    private static readonly IBrush NodeShadow = Brush.Parse("#99000000");
    public bool ImportantNodesOnly { get; set; }

    public MovesNodesOverlay? NodeOverlay
    {
        get;
        set
        {
            if (field != null) field.Preview = null;
            field = value;
            if (field != null) field.Preview = this;
        }
    }

    public void RedrawScene()
    {
        InvalidateVisual();
        NodeOverlay?.InvalidateVisual();
    }

    internal void DrawNodes(DrawingContext context)
    {
        if (!ShowNodes || DataContext is not MovesEditorViewModel vm) return;
        var model = vm.Game.Character ?? (vm.HasPose ? vm.Model?.Placed.Object : null);
        if (model == null) return;
        DrawDebug(context, vm, model);

        // Same draw order as Model.Draw. The camera, detectors and center go last.
        for (int pass = ImportantNodesOnly ? 1 : 0; pass < 2; pass++)
        {
            foreach (var node in model.NodesAll)
            {
                bool important = node.GetImportantStyle(out float radius, out var color);
                if (important != (pass == 1)) continue;
                if (!_nodePens.TryGetValue(color, out var pen))
                    _nodePens[color] = pen = new Pen(Raylib.Brush(color), 1);
                var point = Screen(node.Start);
                // The gold camera dot can disappear against the white canvas.
                context.DrawEllipse(NodeShadow, null, point, radius + .8, radius + .8);
                context.DrawEllipse(pen.Brush, null, point, radius, radius);
                if (node.Start != node.End)
                    context.DrawLine(pen, point, Screen(node.End));
            }
        }
    }

    private static MoveDebug DebugState(MovesEditorViewModel vm)
    {
        if (vm.Playing) return vm.Game.DebugState;
        if (vm.InRecording && vm.Prediction is { } replay)
            return replay.DebugAt(replay.TickAt(vm.Playhead));

        bool Active(string key) => vm.Move?.Elements("Interval").Any(i =>
            vm.Frame >= MovesDocument.Number(i, "Start") && vm.Frame <= MovesDocument.Number(i, "End")
            && MovesDocument.Number(i, key) == 1) == true;
        return new(Active("Safe"), Active("SafeH"), Active("SafeV"), 1, 1);
    }

    private void DrawDebug(DrawingContext context, MovesEditorViewModel vm, ModelObject model)
    {
        var state = DebugState(vm);
        Vector3 Speed(ModelNode node)
        {
            // A scrub can skip any number of frames. Only a game pose has a reliable previous tick.
            if (!vm.Playing && !vm.InRecording && vm.Scrubber is { } clip && vm.Move is { } move)
            {
                int frame = Math.Max(vm.First, vm.Frame);
                int ticks = Math.Max(1, MovesDocument.Number(move, "MidFrames", 2)) + 1;
                Vector3 At(int index) => _held is Handle.Gravity or Handle.Velocity
                    ? clip.Position(index, node.Name, new Vector3((float)_vx, (float)_vy, 0), (float)_gravity)
                    : clip.Position(index, node.Name);
                return Vector3.Abs(At(frame) - At(Math.Max(vm.First, frame - 1))) / ticks;
            }
            return Vector3.Abs(node.Start - node.End) * state.VelocityScale;
        }

        FormattedText Label(string text) => new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Play, 13, Brushes.White);
        var h = Speed(model.DetectorHorizontalNode);
        var v = Speed(model.DetectorVerticalNode);
        var x = Label($"VelosityX    DetectorH  {h.X:0.#}");
        var y = Label($"VelosityY    DetectorH  {h.Y:0.#}");
        var vx = Label($"DetectorV  {v.X:0.#}");
        var vy = Label($"DetectorV  {v.Y:0.#}");
        double second = Math.Max(x.Width, y.Width) + 22;
        var box = new Rect(8, Bounds.Height - (vm.Playing ? 82 : 52), second + Math.Max(vx.Width, vy.Width) + 9, 44);
        context.FillRectangle(MarkerLabel, box, 4);
        context.DrawText(x, box.Position + new Point(9, 5));
        context.DrawText(y, box.Position + new Point(9, 23));
        context.DrawText(vx, box.Position + new Point(second, 5));
        context.DrawText(vy, box.Position + new Point(second, 23));

        if (!state.Safe && !state.SafeH && !state.SafeV) return;
        var head = Screen((model.GetNode("NTop") ?? model.CenterOfMassNode).Start);
        if (!new Rect(Bounds.Size).Contains(head)) return;
        var badges = new List<FormattedText>(3);
        if (state.Safe) badges.Add(Label("Safe"));
        if (state.SafeH) badges.Add(Label("SafeH"));
        if (state.SafeV) badges.Add(Label("SafeV"));
        double width = badges.Sum(label => label.Width + 26);
        double left = Math.Clamp(head.X - width / 2, 3, Math.Max(3, Bounds.Width - width - 3));
        double top = Math.Max(3, head.Y - 37);
        var check = new Pen(Brushes.LightGreen, 2);
        foreach (var label in badges)
        {
            context.FillRectangle(MarkerLabel, new Rect(left, top, label.Width + 23, 22), 4);
            context.DrawLine(check, new(left + 5, top + 11), new(left + 8, top + 14));
            context.DrawLine(check, new(left + 8, top + 14), new(left + 13, top + 7));
            context.DrawText(label, new Point(left + 17, top + (22 - label.Height) / 2));
            left += label.Width + 26;
        }
    }
}
