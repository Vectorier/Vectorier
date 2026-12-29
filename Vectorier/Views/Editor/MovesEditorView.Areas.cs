using System;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Vectorier.Models.Scene;

namespace Vectorier.Views.Editor;

public partial class MovesEditorView
{
    private AreaElement? _shownArea;

    private void SceneSelectionChanged()
    {
        if (_refreshing || !_active) return;
        if (Preview.SelectedArea != _shownArea)
        {
            InspectorTab.IsChecked = true;
            Refresh();
        }
        else UpdateConditionInspector();
        Redraw();
    }

    private void InspectArea(AreaElement area)
    {
        Title.Text = "Area";
        TitleIcon.IsVisible = true;
        SetGlyph(TitleIcon, "Area");
        Back.IsEnabled = true;
        ToMove.IsVisible = false;
        Up.IsEnabled = Down.IsEnabled = false;

        void Field(string name, Control control, string tip)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("100,*") };
            row.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center });
            Grid.SetColumn(control, 1);
            row.Children.Add(control);
            ToolTip.SetTip(row, tip);
            Fields.Children.Add(row);
        }

        void NumberField(string name, double value, Action<AreaElement, double> apply, bool size = false)
        {
            string initial = value.ToString(CultureInfo.CurrentCulture);
            var box = TextField(initial, text =>
            {
                if (int.TryParse(text, out int number) && (!size || number > 0))
                    Vm.EditArea(area, a => apply(a, number));
                else Refresh();
            });
            box.IsEnabled = !size || area.CanResize;
            Field(name, box, !box.IsEnabled ? "Trick areas have a fixed size of 150 × 200."
                : size ? "Size in game units. Enter a positive whole number." : "Position of the top left corner in game units.");
        }

        Field("Area Name", TextField(area.Name, text => Vm.EditArea(area, a => a.Name = text.Trim())),
            "Match the Area Name on a reaction to test it here.");
        var type = new ComboBox { ItemsSource = AreaElement.KnownTypes, SelectedItem = area.AreaType, HorizontalAlignment = HorizontalAlignment.Stretch };
        type.SelectionChanged += (_, _) =>
        {
            if (!_refreshing && type.SelectedItem is string value && value != area.AreaType)
                Vm.EditArea(area, a => a.AreaType = value);
        };
        Field("Type", type, "Animation tests named reactions. Trick marks a trick region. Catch and Help require the full level.");
        if (area.IsTrick)
            Field("Item Name", TextField(area.ItemName, text => Vm.EditArea(area, a => a.ItemName = text.Trim())), "The trick identifier, including TRICK_.");
        Divider();
        NumberField("X", area.X, (a, n) => a.X = n);
        NumberField("Y", area.Y, (a, n) => a.Y = n);
        NumberField("Width", area.Width, (a, n) => a.Width = n, true);
        NumberField("Height", area.Height, (a, n) => a.Height = n, true);
        Fields.Children.Add(Note(area.AreaType is "Catch" or "Help"
            ? "Catch and Help areas are visible here but only run in the level editor."
            : "Preview only. Areas are saved with levels, outside moves.xml."));
    }
}
