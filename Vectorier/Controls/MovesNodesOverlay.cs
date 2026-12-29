using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Media;
using Vectorier.Gameplay.Rl;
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
}
