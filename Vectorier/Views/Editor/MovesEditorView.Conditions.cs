using System;
using System.Globalization;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using static Vectorier.Services.MoveVisualizer.MovesDocument;

namespace Vectorier.Views.Editor;

public partial class MovesEditorView
{
    private void UpdateConditionInspector()
    {
        if (_refreshing || !_active || !Vm.Ready || Vm.Selected is not { Parent: { } parent } node ||
            !IsReaction(node) && !IsReaction(parent)) return;
        _refreshing = true;
        try
        {
            Fields.Children.Clear();
            BuildInspector(node);
        }
        finally { _refreshing = false; }
    }

    private void ConditionPrompt(Button? add)
    {
        if (add != null) add.IsEnabled = Preview.HasConditionPlatform;
        if (Preview.HasConditionPlatform)
        {
            Fields.Children.Add(Note("All conditions must pass. Open one to adjust its limits in the scene."));
            return;
        }
        Fields.Children.Add(Note("Select one platform in the scene to edit conditions. Areas and the baseplate can’t be used."));
        Fields.Children.Add(Tip(ActionButton("+  Add Platform", Preview.AddPlatform),
            "Create and select a platform for measuring reaction conditions."));
    }

    private void ConditionLink(XElement node)
    {
        string source = (string?)node.Attribute("Type") switch
        {
            "H" => "DetectorH", "V" => "DetectorV", "C" => "Collision", _ => "Choose source"
        };
        string range = ((string?)node.Attribute("Min"), (string?)node.Attribute("Max")) switch
        {
            (null, null) => "No limits", (null, var max) => $"≤ {max}",
            (var min, null) => $"≥ {min}", (var min, var max) => $"{min} to {max}"
        };
        string detail = $"{source}   ·   {range}";
        if (Preview.HasConditionPlatform)
        {
            Link(Caption(node), node, detail);
            return;
        }
        var row = new DockPanel { Margin = new Thickness(5, 4) };
        if (Direction(node) is { } icon)
        {
            var glyph = Glyph(icon, 16);
            glyph.Margin = new Thickness(0, 0, 9, 0);
            row.Children.Add(glyph);
        }
        var lines = new StackPanel { Spacing = 2 };
        lines.Children.Add(new TextBlock { Text = Caption(node), TextWrapping = TextWrapping.Wrap });
        lines.Children.Add(Note(detail));
        row.Children.Add(lines);
        Fields.Children.Add(row);
    }

    private void ConditionInspector(XElement node, Action<string> field)
    {
        if (!Preview.HasConditionPlatform)
        {
            ConditionPrompt(null);
            return;
        }
        if (Vm.Previewing) Vm.Stop();
        Fields.Children.Add(Note(Help(node, node.Name.LocalName)));
        if (node.Name.LocalName is "VelosityX" or "VelosityY")
            Fields.Children.Add(Note("The blue dot shows the runner’s signed speed at this frame. The selected contact must also occur for the reaction to start."));
        field("Type");
        if (node.Name.LocalName is "DeltaX" or "DeltaY")
        {
            int selected = Number(node, "Corner", -1);
            var corners = new UniformGrid { Columns = 2 };
            string[] names = ["Top Left", "Top Right", "Bottom Right", "Bottom Left"];
            foreach (int i in new[] { 0, 1, 3, 2 })
            {
                var button = new ToggleButton
                {
                    Content = new TextBlock { Text = names[i], TextWrapping = TextWrapping.Wrap },
                    IsChecked = i == selected, Classes = { "tool" }, Margin = new Thickness(1),
                    HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center
                };
                button.Bind(BorderBrushProperty, button.GetResourceObservable("AppBorder"));
                button.Click += (_, _) =>
                {
                    button.IsChecked = true;
                    if (selected != i) Vm.SetValues(node, ("Corner", i));
                };
                AutomationProperties.SetName(button, names[i]);
                corners.Children.Add(Tip(button, $"Measure from the {names[i].ToLowerInvariant()} corner. Left and right swap when facing left."));
            }
            Fields.Children.Add(Row(node, "Corner", corners));
            if (selected is < 0 or > 3) Fields.Children.Add(Note("Choose a corner to set the origin. The guide uses top left until then."));
        }

        Section("Limits", Tip(ActionButton("Fit Limits", () => { Vm.Stop(); Preview.FrameCondition(); }),
            "Center the selected platform and both limits in the scene."));
        Fields.Children.Add(Note("Drag Min or Max in the scene, or type an exact value. Both endpoints count."));
        foreach (string key in new[] { "Min", "Max" })
        {
            if (node.Attribute(key) is not { } attribute)
            {
                Fields.Children.Add(Row(node, key, ActionButton("+  Set Limit", () =>
                    Vm.SetValues(node, (key, Preview.LimitValue(key))))));
                continue;
            }
            var line = new DockPanel();
            var remove = ActionButton("×", () => Vm.Edit(attribute.Remove));
            remove.Classes.Add("tool");
            DockPanel.SetDock(remove, Dock.Right);
            line.Children.Add(Tip(remove, $"Remove the {Friendly(key).ToLowerInvariant()} so the range is open on this side."));
            var input = TextField(attribute.Value, value =>
            {
                if ((double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ||
                     double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out n)) &&
                    float.IsFinite((float)n) && (n >= 0 || node.Name.LocalName is not ("Width" or "Height")))
                    Vm.SetValues(node, (key, n));
                else
                {
                    Vm.Select(node);
                    Vm.Status = node.Name.LocalName is "Width" or "Height" ? "Enter a non-negative size." : "Enter a number.";
                }
            });
            input.TextAlignment = TextAlignment.Right;
            line.Children.Add(input);
            Fields.Children.Add(Row(node, key, line));
        }
        if (node.Attribute("Min") != null && node.Attribute("Max") != null && Preview.LimitValue("Min") > Preview.LimitValue("Max"))
            Fields.Children.Add(Note("This reaction can’t start until the minimum is at or below the maximum."));
        Divider();
        Fields.Children.Add(Tip(ActionButton("Remove Condition", () => Vm.Edit(node.Remove, node.Parent!)),
            "Remove this test from the reaction. You can undo this change."));
    }
}
