using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Vectorier.Controls;

/// <summary>These lists only virtualize rows. The editor draws and manages the selection.</summary>
internal static class VirtualRows
{
    public static void Attach(ListBox list)
    {
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedIndex >= 0)
                list.SelectedIndex = -1;
        };

        // The rows can't take focus. End can get stuck looking for a focusable last row.
        list.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key is not (Key.Home or Key.End) || e.Source != list)
                return;
            e.Handled = true;
            if (list.ItemCount > 0)
                list.ScrollIntoView(e.Key == Key.End ? list.ItemCount - 1 : 0);
        }, RoutingStrategies.Tunnel);
    }
}
