using Avalonia.Controls;
using Avalonia.Input;
using Vectorier.ViewModels.Editor;

namespace Vectorier.Views.Editor;

public partial class MovesAreaView : UserControl
{
    public MovesAreaView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (DataContext is MovesAreaViewModel vm) await vm.LoadImageAsync();
        };
        Unloaded += (_, _) => (DataContext as MovesAreaViewModel)?.ReleaseImage();
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || e.Source is not TextBox) return;
            Focusable = true;
            Focus();
            e.Handled = true;
        };
    }
}
