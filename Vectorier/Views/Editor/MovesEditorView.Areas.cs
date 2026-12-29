using Vectorier.ViewModels.Editor;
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
        Avalonia.Controls.ToolTip.SetTip(Title, "Area");
        TitleIcon.IsVisible = true;
        SetGlyph(TitleIcon, "Area");
        Back.IsEnabled = true;
        ToMove.IsVisible = false;
        Up.IsEnabled = Down.IsEnabled = false;

        Fields.Children.Add(new MovesAreaView { DataContext = new MovesAreaViewModel(Vm, area) });
    }
}
