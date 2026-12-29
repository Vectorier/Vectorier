using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Vectorier.ViewModels.Editor;
using static Vectorier.Services.MoveVisualizer.MovesDocument;

namespace Vectorier.Controls;

public sealed class MovesTimeline : Control
{
    private const int Ruler = 25, Row = 28;
    private enum Drag { None, Scrub, Start, End, Slide, Key, Pan }
    private sealed record Track(XElement Node, string Label, int First, int Last);
    private readonly List<Track> _tracks = new();
    private MovesEditorViewModel Editor => (MovesEditorViewModel)DataContext!;
    private static readonly Cursor Hand = new(StandardCursorType.Hand);
    private static readonly Cursor Resize = new(StandardCursorType.SizeWestEast);
    private Drag _drag;
    private Track? _track;
    private XElement? _key;
    private XElement? _move;
    private int _first, _last, _anchor, _top, _keyFrame;
    private double _zoom = 1, _offset, _pan;
    private double Left => Math.Clamp(Bounds.Width * .24, 94, 164);
    private double Unit => Math.Max(1, Bounds.Width - Left - 8) * _zoom / (Editor.LastFrame + 1);
    private double X(double frame) => Left + (frame - _offset) * Unit;
    private int At(double x) => (int)Math.Clamp(Math.Floor((x - Left) / Unit + _offset), 0, Editor.LastFrame);
    private int VisibleRows => Math.Max(1, (int)((Bounds.Height - Ruler) / Row));
    private double CursorFrame => Editor.Playing && Editor.Game.MoveName == Editor.Move?.Name.LocalName ? Editor.Game.CurrentFrame : Editor.Playhead;
    private static readonly IBrush Blue = Brush.Parse("#3379B5"), Green = Brush.Parse("#317F78"), Red = Brush.Parse("#E05243");

    private double MaxZoom => Math.Max(1, Editor.LastFrame / 2.0);
    public event Action? ZoomChanged;
    public double ZoomLevel
    {
        get => MaxZoom > 1 ? Math.Log(_zoom, MaxZoom) : 0;
        set => Zoom(Math.Pow(MaxZoom, value) / _zoom);
    }

    public void UpdateTracks()
    {
        _tracks.Clear();
        if (_move != Editor.Move)
        {
            _move = Editor.Move;
            _zoom = 1;
            _offset = _top = 0;
        }
        _zoom = Math.Min(_zoom, MaxZoom);
        Pan(_offset);
        ZoomChanged?.Invoke();
        if (_move != null)
        {
            _tracks.Add(new(_move, _move.Name.LocalName, Editor.First, Editor.Last));
            int index = 0;
            foreach (var interval in _move.Elements("Interval"))
            {
                index++;
                var names = interval.Elements().Where(x => x.Name != "OnFrame").Select(x => x.Name == "Keys"
                    ? (string?)x.Attribute("Key") ?? "Key" : x.Name.LocalName switch
                    {
                        "OnEnd" => "End", "OnTrigger" => "Trigger", "OnArea" => "Area", "OnCollision" => "Collision",
                        "DetectorH" => "H detector", "DetectorV" => "V detector", _ => x.Name.LocalName
                    }).Distinct().ToArray();
                string label = (string?)interval.Attribute("Groups") ?? (names.Length == 0
                    ? interval.HasElements ? "Frame events" : $"Interval {index}" : string.Join(", ", names));
                _tracks.Add(new(interval, label, Number(interval, "Start"), Number(interval, "End")));
            }
        }
        int selected = _tracks.FindIndex(t => t.Node == Editor.Selected || (t.Node != _move && Editor.Selected.Ancestors().Contains(t.Node)));
        if (selected >= 0 && _drag == Drag.None && (selected < _top || selected >= _top + VisibleRows))
            _top = Math.Max(0, selected - 1);
        _top = Math.Clamp(_top, 0, Math.Max(0, _tracks.Count - VisibleRows));
        InvalidateVisual();
    }

    public void Follow()
    {
        if (_zoom > 1 && _drag == Drag.None && (X(CursorFrame) < Left || X(CursorFrame + 1) > Bounds.Width))
            Pan(CursorFrame - (Editor.LastFrame + 1) / _zoom / 2);
        InvalidateVisual();
    }

    public void Zoom(double factor, double? at = null)
    {
        double x = at ?? X(CursorFrame) + Unit / 2;
        double frame = (x - Left) / Unit + _offset;
        _zoom = Math.Clamp(factor * _zoom, 1, MaxZoom);
        Pan(frame - (x - Left) / Unit);
        ZoomChanged?.Invoke();
    }

    private void Pan(double start)
    {
        _offset = Math.Clamp(start, 0, (Editor.LastFrame + 1) * (1 - 1 / _zoom));
        InvalidateVisual();
    }

    public override void Render(DrawingContext c)
    {
        c.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (_tracks.Count == 0 || Bounds.Width <= Left) return;
        bool dark = ActualThemeVariant == ThemeVariant.Dark;
        var ink = dark ? Brushes.Gainsboro : Brushes.DarkSlateGray;
        var line = new Pen(Brush.Parse(dark ? "#414449" : "#DCE0E5"));
        var header = Brush.Parse(dark ? "#303338" : "#F0F2F5");
        var selected = Brush.Parse(dark ? "#304862" : "#DCEBF9");
        void Text(string s, double x, double y, IBrush brush) => c.DrawText(
            new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, 11, brush), new(x, y));
        c.FillRectangle(header, new Rect(0, 0, Bounds.Width, Ruler));
        Text("Frames", 9, 5, ink);
        c.DrawLine(line, new(Left, 0), new(Left, Bounds.Height));
        int step = 1;
        while (step * Unit < 32 && step < 1000000) step *= 2;
        for (int i = (int)Math.Ceiling(_offset / step) * step; i <= Editor.LastFrame && X(i) < Bounds.Width; i += step)
        {
            double x = X(i) + Unit / 2;
            Text(i.ToString(), x - 3, 4, ink);
            c.DrawLine(line, new(x, 19), new(x, Bounds.Height));
        }
        for (int i = _top; i < _tracks.Count; i++)
        {
            int y = Ruler + Row * (i - _top);
            if (y > Bounds.Height) break;
            var track = _tracks[i];
            bool active = track.Node == Editor.Selected || (i != 0 && Editor.Selected.Ancestors().Contains(track.Node));
            if (active) c.FillRectangle(selected, new Rect(0, y, Bounds.Width, Row));
            c.DrawLine(line, new(0, y), new(Bounds.Width, y));
            using (c.PushClip(new Rect(0, y, Left - 3, Row)))
                Text(track.Label, 9, y + 6, ink);
            using (c.PushClip(new Rect(Left, y, Bounds.Width - Left, Row)))
            {
                int a = track == _track ? _first : track.First, b = track == _track ? _last : track.Last;
                double x = X(a), end = X(b) + Unit;
                var box = new Rect(x + 1, y + 4, Math.Max(4, end - x - 2), Row - 8);
                c.FillRectangle(i == 0 ? Green : active ? Blue : Brushes.SlateGray, box, 3);
                if (box.Width > 18)
                    foreach (double grip in new[] { box.Left + 4, box.Right - 4 })
                        c.DrawLine(new Pen(Brushes.White), new(grip, y + 9), new(grip, y + 19));
                if (box.Width > 64) Text($"{a} – {b}", Math.Max(x, Left) + 9, y + 6, Brushes.White);
                foreach (var evt in track.Node.Elements("OnFrame"))
                {
                    int frame = evt == _key ? _keyFrame : Number(evt, "Frame");
                    if (track == _track && _drag == Drag.Slide) frame += _first - track.First;
                    double key = X(frame) + Unit / 2;
                    using (c.PushTransform(Matrix.CreateRotation(Math.PI / 4) * Matrix.CreateTranslation(key, y + Row / 2)))
                        c.DrawRectangle(frame < a || frame > b ? Red : Brushes.Gold, new Pen(Brushes.SaddleBrown), new Rect(-4, -4, 8, 8));
                }
            }
        }
        if (Editor.Playing && Editor.Game.MoveName != Editor.Move?.Name.LocalName) return;
        double cursor = X(CursorFrame) + Unit / 2;
        if (cursor >= Left && cursor <= Bounds.Width)
        {
            c.DrawLine(new Pen(Red, 1.5), new(cursor, 17), new(cursor, Bounds.Height));
            string label = Math.Round(CursorFrame).ToString();
            double half = Math.Max(13, label.Length * 3.5 + 4);
            double center = Math.Clamp(cursor, half, Bounds.Width - half);
            c.FillRectangle(Red, new Rect(center - half, 1, 2 * half, 19), 3);
            Text(label, center - label.Length * 3.2, 3, Brushes.White);
        }
        if (_tracks.Count > VisibleRows)
        {
            double height = Math.Max(1, Bounds.Height - Ruler) / _tracks.Count;
            c.FillRectangle(Brushes.Gray, new Rect(Bounds.Width - 4, Ruler + _top * height, 4, height * VisibleRows));
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        if (_tracks.Count == 0) return;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control)) Zoom(Math.Pow(1.3, e.Delta.Y), e.GetPosition(this).X);
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) || e.Delta.X != 0)
            Pan(_offset - (e.Delta.X != 0 ? e.Delta.X : e.Delta.Y) * 40 / Unit);
        else _top = Math.Clamp(_top - Math.Sign(e.Delta.Y), 0, Math.Max(0, _tracks.Count - VisibleRows));
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (_tracks.Count == 0) return;
        Focus();
        var p = e.GetPosition(this);
        if (e.GetCurrentPoint(this).Properties.IsMiddleButtonPressed)
        {
            _pan = p.X + _offset * Unit;
            _drag = Drag.Pan;
        }
        else if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _anchor = At(p.X);
            _drag = Drag.Scrub;
            int row = _top + (int)((p.Y - Ruler) / Row);
            if (p.Y >= Ruler && row < _tracks.Count)
            {
                var track = _tracks[row];
                if (p.X < Left)
                {
                    _drag = Drag.None;
                    Editor.Select(track.Node);
                    Editor.Scrub(track.First);
                    return;
                }
                _key = track.Node.Elements("OnFrame").FirstOrDefault(x => Math.Abs(p.X - X(Number(x, "Frame")) - Unit / 2) <= 7);
                if (_key != null)
                {
                    _drag = Drag.Key;
                    _keyFrame = Number(_key, "Frame");
                    _anchor = Math.Clamp(_keyFrame, 0, Editor.LastFrame);
                }
                else if (_anchor >= track.First && _anchor <= track.Last && track.First >= 0)
                {
                    _track = track;
                    _first = track.First;
                    _last = track.Last;
                    double l = p.X - X(_first), r = X(_last) + Unit - p.X;
                    _drag = Math.Min(l, r) > 7 ? Drag.Slide : l < r ? Drag.Start : Drag.End;
                }
                Editor.Select(_key ?? track.Node);
            }
            Editor.Scrub(_anchor);
        }
        else return;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        var p = e.GetPosition(this);
        if (e.Pointer.Captured != this)
        {
            int row = _top + (int)((p.Y - Ruler) / Row);
            var track = p.Y >= Ruler && row < _tracks.Count ? _tracks[row] : null;
            bool trim = track != null && (Math.Abs(p.X - X(track.First)) < 7 || Math.Abs(p.X - X(track.Last) - Unit) < 7);
            Cursor = trim ? Resize : Hand;
            var evt = track?.Node.Elements("OnFrame").FirstOrDefault(x => Math.Abs(p.X - X(Number(x, "Frame")) - Unit / 2) <= 7);
            string hint = p.Y < Ruler ? "Drag to scrub · Ctrl + wheel to zoom · middle drag to pan"
                : p.X < Left ? track?.Label ?? "Select a track"
                : trim ? "Drag to trim" : "Drag a bar to move it. Drag a diamond to move an event.";
            if (evt != null && track != null)
            {
                int f = Number(evt, "Frame");
                hint = $"Frame {f} · Drag to move event" + (f < track.First || f > track.Last ? " · Outside interval" : "");
            }
            if (!Equals(ToolTip.GetTip(this), hint)) ToolTip.SetTip(this, hint);
            return;
        }
        if (_drag == Drag.Pan) { Pan((_pan - p.X) / Unit); return; }
        int frame = At(p.X);
        if (_key?.Parent is { } interval)
        {
            int start = Math.Clamp(Number(interval, "Start"), 0, Editor.LastFrame);
            int end = Math.Clamp(Number(interval, "End"), start, Editor.LastFrame);
            frame = _keyFrame = Math.Clamp(frame, start, end);
        }
        if (_track is { } t)
        {
            int delta = frame - _anchor;
            if (_drag == Drag.Start) _first = Math.Clamp(t.First + delta, 0, t.Last);
            else if (_drag == Drag.End) _last = Math.Clamp(t.Last + delta, t.First, Editor.LastFrame);
            else
            {
                delta = Math.Clamp(delta, -t.First, Math.Max(0, Editor.LastFrame - t.Last));
                _first = t.First + delta;
                _last = t.Last + delta;
            }
        }
        Editor.Scrub(frame);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (e.Pointer.Captured != this) return;
        var track = _track;
        var key = _key;
        e.Pointer.Capture(null);
        if (key != null && Number(key, "Frame") != _keyFrame) Editor.SetValues(key, ("Frame", _keyFrame));
        else if (track != null && (track.First != _first || track.Last != _last))
        {
            bool move = track.Node == _move;
            Editor.Edit(() =>
            {
                track.Node.SetAttributeValue(move ? "FirstFrame" : "Start", _first);
                track.Node.SetAttributeValue(move ? "EndFrame" : "End", _last);
                if (!move && _first - track.First == _last - track.Last)
                    foreach (var evt in track.Node.Elements("OnFrame"))
                        evt.SetAttributeValue("Frame", Number(evt, "Frame") + _first - track.First);
            });
            if (track.Node.Elements("OnFrame").Any(x => Number(x, "Frame") < _first || Number(x, "Frame") > _last))
                Editor.Status = "Red diamonds are outside the interval. Drag them inside to enable those events.";
        }
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        _drag = Drag.None;
        _key = null;
        _track = null;
        InvalidateVisual();
    }
}
