using Avalonia.Controls;
using Avalonia.Layout;
using Vectorier.ViewModels.Editor;
using Vectorier.Models.Scene;

namespace Vectorier.Views.Editor;

public partial class MovesEditorView
{
    private AreaElement? _shownArea;
    private TrapezoidElement? _shownSlope;
    private bool _inspectingSlope;

    private void SceneSelectionChanged()
    {
        if (_refreshing || !_active) return;
        if (Preview.SelectedArea != _shownArea || Preview.SelectedTrapezoid != _shownSlope)
        {
            InspectorTab.IsChecked = true;
            Refresh();
        }
        else UpdateConditionInspector();
        Redraw();
    }

    private void SlopeField(TrapezoidElement slope, string label)
    {
        var row = new Grid { ColumnDefinitions = new("90,*") };
        row.Children.Add(new TextBlock { Text = label, Classes = { "dim" }, VerticalAlignment = VerticalAlignment.Center });
        var type = Choice(slope.TrapezoidType.ToString(), ["Uphill", "Downhill"], 1,
            value => { Vm.SetSlope(slope, value == "1" ? 1 : 2); Refresh(); },
            ["Rises from left to right.", "Falls from left to right."]);
        type.HorizontalAlignment = HorizontalAlignment.Stretch;
        Grid.SetColumn(type, 1);
        row.Children.Add(type);
        Fields.Children.Add(row);
    }

    private void InspectSlope(TrapezoidElement slope)
    {
        Title.Text = "Trapezoid";
        ToolTip.SetTip(Title, "Trapezoid");
        TitleIcon.IsVisible = true;
        SetGlyph(TitleIcon, "Trapezoid");
        Back.IsEnabled = true;
        ToMove.IsVisible = false;
        Up.IsEnabled = Down.IsEnabled = false;
        SlopeField(slope, "Type");
    }

    private void InspectArea(AreaElement area)
    {
        Title.Text = "Area";
        Avalonia.Controls.ToolTip.SetTip(Title, "Area");
        TitleIcon.IsVisible = true;
        SetGlyph(TitleIcon, "Area");
        Back.IsEnabled = true;
        ToMove.IsVisible = false;
        Up.IsEnabled = Down.IsEnabled = false;

        Fields.Children.Add(new MovesAreaView { DataContext = new MovesAreaViewModel(Vm, area) });
    }
}
