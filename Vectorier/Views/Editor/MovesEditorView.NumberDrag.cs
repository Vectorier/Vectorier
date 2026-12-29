using System;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Vectorier.Views.Editor;

public partial class MovesEditorView
{
    private Action? _cancelNumberDrag;
    private static readonly Cursor NumberCursor = new(StandardCursorType.SizeWestEast);

    private void EnableNumberDrag(XElement node, string name, TextBlock label, Control control)
    {
        var panel = control as DockPanel;
        var slider = panel?.Children.OfType<Slider>().FirstOrDefault();
        var input = control as TextBox ?? panel?.Children.OfType<TextBox>().FirstOrDefault();
        bool limit = name is "Min" or "Max";
        if (slider == null && (!limit && name is not ("Priority" or "ID" or "Start" or "End" or "FirstFrame" or "EndFrame") || input == null)) return;

        var readout = panel?.Children.OfType<TextBlock>().FirstOrDefault();
        string? original = input?.Text ?? readout?.Text;
        if (!double.TryParse(original, NumberStyles.Float, CultureInfo.InvariantCulture, out double start) || !double.IsFinite(start)) return;
        bool whole = name is "Priority" or "ID" or "Start" or "End" or "FirstFrame" or "EndFrame" or "Frame" or "MidFrames" or "ItemID" or "Trick" or "Type" or "SubType";
        bool nonnegative = whole && name is not ("ID" or "Priority") || name is "DeltaDetectorH" or "DeltaDetectorV" ||
            limit && node.Name.LocalName is "Width" or "Height";
        double min = slider?.Minimum ?? (nonnegative ? 0 : int.MinValue);
        double max = slider?.Maximum ?? int.MaxValue;
        double step = name == "Gravity" || limit || slider?.TickFrequency == .1 ? .1 : 1;
        string hint = $"Drag left or right. Shift snaps to { (name == "Gravity" ? "0.5" : "5") }." +
            (whole ? "" : " Ctrl makes finer adjustments.");
        label.Cursor = NumberCursor;
        ToolTip.SetTip(label, Help(node, name) + "\n" + hint);

        IPointer? pointer = null;
        double down = 0, current = start;
        bool moved = false;

        void Display(double value)
        {
            current = value;
            if (slider != null) slider.Value = value;
            string text = value == start ? original! : value.ToString("0.########", CultureInfo.InvariantCulture);
            if (input != null) input.Text = text;
            if (readout != null) readout.Text = text;
        }

        void Finish(bool commit)
        {
            if (pointer == null) return;
            var captured = pointer;
            pointer = null;
            _cancelNumberDrag = null;
            captured.Capture(null);
            Preview.EndNumberPreview();
            if (!commit || !moved || current == start)
            {
                Display(start);
                if (commit && !moved) { input?.Focus(); input?.SelectAll(); }
                return;
            }
            Vm.SetValues(node, (name, current.ToString("0.########", CultureInfo.InvariantCulture)));
        }

        void Attach(Control handle)
        {
            handle.AddHandler(PointerPressedEvent, (_, e) =>
            {
                if (_cancelNumberDrag != null || Preview.IsDragging || !e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed) return;
                if (handle == input && input.IsFocused) return;
                if (input != null && input.Text != original) return;
                Preview.Focus();
                if (!handle.IsAttachedToVisualTree()) return;
                down = e.GetPosition(null).X;
                moved = false;
                pointer = e.Pointer;
                _cancelNumberDrag = () => Finish(false);
                pointer.Capture(handle);
                e.Handled = true;
            }, RoutingStrategies.Tunnel);
            handle.AddHandler(PointerMovedEvent, (_, e) =>
            {
                if (pointer != e.Pointer) return;
                double dx = e.GetPosition(null).X - down;
                if (!moved && Math.Abs(dx) < 3) return;
                moved = true;
                double increment = step;
                if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) increment = name == "Gravity" ? .5 : 5;
                else if (!whole && (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0) increment /= 10;
                double raw = start + dx * increment / 4;
                double value = Math.Round(raw / increment, MidpointRounding.AwayFromZero) * increment;
                value = Math.Clamp(Math.Round(value, 8), min, max);
                if (value == current) return;
                Vm.Stop();
                Display(value == 0 ? 0 : value);
                Preview.PreviewNumber(node, name, current);
                e.Handled = true;
            }, RoutingStrategies.Tunnel, true);
            handle.AddHandler(PointerReleasedEvent, (_, e) =>
            {
                if (pointer != e.Pointer) return;
                e.Handled = true;
                Finish(true);
            }, RoutingStrategies.Tunnel, true);
            handle.PointerCaptureLost += (_, e) => { if (pointer == e.Pointer) Finish(false); };
        }

        Attach(label);
        if (input != null) Attach(input);
        else if (readout != null) { readout.Cursor = NumberCursor; Attach(readout); }
    }
}

