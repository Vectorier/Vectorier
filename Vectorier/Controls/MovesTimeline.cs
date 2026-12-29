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
    private const int Ruler = 25, Prediction = 22;
    private int Row { get; set; } = 28;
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
    private double _labelWidth;
    private double Left => Math.Min(_labelWidth, Math.Max(94, Bounds.Width * .55));
    private double Unit => Math.Max(1, Bounds.Width - Left - 8) * _zoom / (Editor.TimelineLast + 1);
    private double X(double frame) => Left + (frame - _offset) * Unit;
    private int At(double x) => (int)Math.Clamp(Math.Floor((x - Left) / Unit + _offset), 0, Editor.TimelineLast);
    private int TracksTop => Ruler + (Editor.PredictionSegments.Count > 1 ? Prediction : 0);
    private int VisibleRows => Math.Max(1, (int)((Bounds.Height - TracksTop) / Row));
    private int MaxTop => Math.Max(0, _tracks.Count - VisibleRows);
    private double CursorFrame => Editor.Playing && Editor.Game.MoveName == Editor.Move?.Name.LocalName ? Editor.Game.CurrentFrame : Editor.Playhead;
    private static readonly IBrush Blue = Brush.Parse("#3379B5"), Red = Brush.Parse("#E05243");

    private double MaxZoom => Math.Max(1, Editor.TimelineLast / 2.0);
    public event Action? ZoomChanged;
    public double ZoomLevel
    {
        get => MaxZoom > 1 ? Math.Log(_zoom, MaxZoom) : 0;
        set => Zoom(Math.Pow(MaxZoom, value) / _zoom);
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (e.WidthChanged) MeasureLabels();
    }

    private void MeasureLabels()
    {
        Row = 28;
        if (Left >= _labelWidth) return;
        foreach (var track in _tracks)
        {
            var text = new FormattedText(track.Label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, 11, Brushes.Black)
            {
                MaxTextWidth = Left - 13
            };
            Row = Math.Max(Row, (int)Math.Ceiling(text.Height) + 12);
        }
    }

    public void UpdateTracks()
    {
        _tracks.Clear();
        _labelWidth = 94;
        Cursor = Cursor.Default;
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
            int index = 0;
            foreach (var interval in _move.Elements("Interval"))
            {
                index++;
                var names = interval.Elements().Where(x => x.Name != "OnFrame").Select(x => x.Name == "Keys"
                    ? (string?)x.Attribute("Key") ?? "Key" : x.Name.LocalName switch
                    {
                        "OnEnd" => "On End", "OnTrigger" => "Trigger", "OnArea" => "Area", "OnCollision" => "Collision",
                        _ => x.Name.LocalName
                    }).Distinct().ToArray();
                string label = (string?)interval.Attribute("Groups") ?? (names.Length == 0
                    ? interval.HasElements ? "Frame Events" : $"Interval {index}" : string.Join(", ", names));
                var text = new FormattedText(label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, 11, Brushes.Black);
                _labelWidth = Math.Max(_labelWidth, Math.Ceiling(text.Width) + 18);
                _tracks.Add(new(interval, label, Number(interval, "Start"), Number(interval, "End")));
            }
        }
        MeasureLabels();
        int selected = _tracks.FindIndex(t => Editor.Selected.AncestorsAndSelf().Contains(t.Node));
        if (selected >= 0 && _drag == Drag.None && (selected < _top || selected >= _top + VisibleRows))
            _top = Math.Max(0, selected - Math.Min(1, VisibleRows - 1));
        _top = Math.Clamp(_top, 0, MaxTop);
        InvalidateVisual();
    }

    public void Follow()
    {
        if (_zoom > 1 && _drag == Drag.None && (X(CursorFrame) < Left || X(CursorFrame + 1) > Bounds.Width))
            Pan(CursorFrame - (Editor.TimelineLast + 1) / _zoom / 2);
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
        _offset = Math.Clamp(start, 0, (Editor.TimelineLast + 1) * (1 - 1 / _zoom));
        InvalidateVisual();
    }

    public override void Render(DrawingContext c)
    {
        c.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (_move == null || Bounds.Width <= Left) return;
        _top = Math.Min(_top, MaxTop);
        bool dark = ActualThemeVariant == ThemeVariant.Dark;
        var ink = dark ? Brushes.Gainsboro : Brushes.DarkSlateGray;
        var line = new Pen(Brush.Parse(dark ? "#414449" : "#DCE0E5"));
        var header = Brush.Parse(dark ? "#303338" : "#F0F2F5");
        var selected = Brush.Parse(dark ? "#304862" : "#DCEBF9");
        void Text(string s, double x, double y, IBrush brush, double width = 0, string? compact = null)
        {
            var formatted = new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, 11, brush);
            if (compact != null && formatted.Width > width)
            {
                Text(compact, x, y, brush, width);
                return;
            }
            if (width > 0)
            {
                formatted.MaxTextWidth = width;
                if (x >= Left)
                {
                    formatted.MaxLineCount = 1;
                    formatted.Trimming = TextTrimming.CharacterEllipsis;
                }
            }
            c.DrawText(formatted, new(x, y));
        }
        c.FillRectangle(header, new Rect(0, 0, Bounds.Width, Ruler));
        c.DrawLine(line, new(Left, 0), new(Left, Bounds.Height));
        int step = 1;
        while (step * Unit < 32 && step < 1000000) step *= 2;
        for (int i = (int)Math.Ceiling(_offset / step) * step; i <= Editor.TimelineLast && X(i) < Bounds.Width; i += step)
        {
            double x = X(i) + Unit / 2;
            if (x > Bounds.Width) break;
            string tick = i.ToString();
            Text(tick, Math.Clamp(x - tick.Length * 3, Left, Math.Max(Left, Bounds.Width - tick.Length * 7)), 4, ink);
            c.DrawLine(line, new(x, 19), new(x, Bounds.Height));
        }
        double sourceEnd = Math.Clamp(X(Editor.LastFrame + 1), Left, Bounds.Width);
        for (int i = _top; i < _tracks.Count; i++)
        {
            int y = TracksTop + Row * (i - _top);
            if (y > Bounds.Height) break;
            var track = _tracks[i];
            bool active = Editor.Selected.AncestorsAndSelf().Contains(track.Node);
            if (active) c.FillRectangle(selected, new Rect(0, y, Bounds.Width, Row));
            c.DrawLine(line, new(0, y), new(Bounds.Width, y));
            Text(track.Label, 9, y + 6, ink, Left - 13);
            if (sourceEnd <= Left) continue;
            using (c.PushClip(new Rect(Left, y, sourceEnd - Left, Row)))
            {
                int a = track == _track ? _first : track.First, b = track == _track ? _last : track.Last;
                double x = X(a), end = X(b) + Unit;
                var box = new Rect(x + 1, y + 4, Math.Max(4, end - x - 2), Row - 8);
                c.FillRectangle(active ? Blue : Brushes.SlateGray, box, 3);
                if (box.Width > 18)
                    foreach (double grip in new[] { box.Left + 4, box.Right - 4 })
                        c.DrawLine(new Pen(Brushes.White), new(grip, y + Row / 2 - 5), new(grip, y + Row / 2 + 5));
                int EventFrame(XElement evt)
                {
                    int frame = evt == _key ? _keyFrame : Number(evt, "Frame");
                    return track == _track && _drag == Drag.Slide ? frame + _first - track.First : frame;
                }

                // Find a gap between diamonds for the interval label.
                double labelX = Math.Max(x, Left) + 9, right = Math.Min(end, sourceEnd) - 9;
                var caption = right - labelX > 46 ? new FormattedText($"{a} – {b}", CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight, Typeface.Default, 11, Brushes.White) : null;
                foreach (int frame in track.Node.Elements("OnFrame").Select(EventFrame).Order())
                {
                    double key = X(frame) + Unit / 2;
                    if (caption != null && key + 9 > labelX && key - 9 < labelX + caption.Width)
                        labelX = key + 9;
                    using (c.PushTransform(Matrix.CreateRotation(Math.PI / 4) * Matrix.CreateTranslation(key, y + Row / 2)))
                        c.DrawRectangle(frame < a || frame > b ? Red : Brushes.Gold, new Pen(Brushes.SaddleBrown), new Rect(-4, -4, 8, 8));
                }
                if (caption != null && labelX + caption.Width <= right)
                    c.DrawText(caption, new Point(labelX, y + Row / 2 - 8));
            }
        }
        var shade = Brush.Parse(dark ? "#80121417" : "#709DA3AB");
        double start = Math.Clamp(X(Editor.PreviewFirst), Left, Bounds.Width);
        double finish = Math.Clamp(X(Editor.Last + 1), Left, Bounds.Width);
        c.FillRectangle(shade, new Rect(Left, 0, start - Left, Bounds.Height));
        if (Editor.Last < Editor.TimelineLast)
            c.FillRectangle(shade, new Rect(finish, 0, Bounds.Width - finish, Bounds.Height));

        // The recorded moves are a scrub strip. Only intervals have resize grips.
        if (TracksTop > Ruler)
        {
            c.FillRectangle(header, new Rect(0, Ruler, Left, Prediction));
            Text("Prediction", 9, Ruler + 3, ink);
            var initial = Brush.Parse(dark ? "#314A52" : "#DBEAF2");
            var reaction = Brush.Parse(dark ? "#354F48" : "#D1E8E2");
            var divider = new Pen(Brush.Parse(dark ? "#89A99E" : "#69988D"));
            for (int i = 0; i < Editor.PredictionSegments.Count; i++)
            {
                var segment = Editor.PredictionSegments[i];
                double x = Math.Max(Left, X(segment.Start));
                double width = Math.Min(Bounds.Width, X(segment.End + 1)) - x;
                if (width <= 0) continue;
                c.FillRectangle(i == 0 ? initial : reaction, new Rect(x, Ruler, width, Prediction));
                c.DrawLine(divider, new(x, Ruler), new(x, TracksTop));
                if (width > 22)
                {
                    string compact = i == 0 ? "Start" : $"#{i}";
                    Text(segment.Name, x + 4, Ruler + 3, ink, width - 7, compact);
                }
            }
        }
        if (_tracks.Count > VisibleRows)
        {
            double height = Math.Max(1, Bounds.Height - TracksTop) / _tracks.Count;
            c.FillRectangle(Brushes.Gray, new Rect(Bounds.Width - 4, TracksTop + _top * height, 4, height * VisibleRows));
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
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        if (_move == null) return;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control)) Zoom(Math.Pow(1.3, e.Delta.Y), e.GetPosition(this).X);
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) || e.Delta.X != 0)
            Pan(_offset - (e.Delta.X != 0 ? e.Delta.X : e.Delta.Y) * 40 / Unit);
        else _top = Math.Clamp(_top - Math.Sign(e.Delta.Y), 0, MaxTop);
        InvalidateVisual();
        e.Handled = true;
    }

    private Track? TrackAt(Point p)
    {
        if (p.Y < TracksTop || p.X >= Left && (p.X >= X(Editor.LastFrame + 1) ||
            (p.Y - TracksTop) % Row < 4 || (p.Y - TracksTop) % Row > Row - 4)) return null;
        int index = _top + (int)((p.Y - TracksTop) / Row);
        return index < _tracks.Count ? _tracks[index] : null;
    }

    private XElement? EventAt(Track track, double x) => track.Node.Elements("OnFrame")
        .FirstOrDefault(evt => Number(evt, "Frame") <= Editor.LastFrame && Math.Abs(x - X(Number(evt, "Frame")) - Unit / 2) <= 7);

    private Drag IntervalDrag(Track track, double x)
    {
        double left = x - X(track.First), right = X(track.Last + 1) - x;
        if (left < 0 || right <= 0 || track.First < 0) return Drag.Scrub;
        if (Math.Min(left, right) > Math.Min(7, (left + right) / 3)) return Drag.Slide;
        return left < right ? Drag.Start : Drag.End;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (_move == null || _drag != Drag.None) return;
        Focus();
        var p = e.GetPosition(this);
        if (e.GetCurrentPoint(this).Properties.IsMiddleButtonPressed)
        {
            _pan = p.X + _offset * Unit;
            _drag = Drag.Pan;
            Cursor = Scene.SceneView.HandCursor;
        }
        else if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            var track = TrackAt(p);
            if (p.X < Left)
            {
                if (track == null) return;
                Editor.Select(track.Node);
                Editor.Scrub(Math.Clamp(track.First, 0, Editor.LastFrame));
                e.Handled = true;
                return;
            }
            _anchor = At(p.X);
            _drag = Drag.Scrub;
            if (track != null)
            {
                _key = EventAt(track, p.X);
                if (_key != null)
                {
                    _drag = Drag.Key;
                    _keyFrame = Number(_key, "Frame");
                    _anchor = Math.Clamp(_keyFrame, 0, Editor.LastFrame);
                }
                else
                {
                    _drag = IntervalDrag(track, p.X);
                    if (_drag != Drag.Scrub)
                    {
                        _track = track;
                        _first = track.First;
                        _last = track.Last;
                    }
                }
                if (_drag != Drag.Scrub) Editor.Select(_key ?? track.Node);
            }
            Editor.Scrub(_anchor);
        }
        else return;
        ToolTip.SetIsOpen(this, false);
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    private string Hover(Point p)
    {
        Cursor = Cursor.Default;
        double cursor = X(CursorFrame) + Unit / 2;
        double half = Math.Max(13, Math.Round(CursorFrame).ToString().Length * 3.5 + 4);
        if (cursor >= Left && cursor <= Bounds.Width && p.Y is >= 1 and <= 20 &&
            Math.Abs(p.X - Math.Clamp(cursor, half, Bounds.Width - half)) <= half &&
            (!Editor.Playing || Editor.Game.MoveName == Editor.Move?.Name.LocalName))
        {
            Cursor = Hand;
            return "Drag to scrub";
        }
        var track = TrackAt(p);
        if (p.X < Left)
        {
            if (track != null) Cursor = Hand;
            return track?.Label ?? "";
        }
        if (track != null)
        {
            if (EventAt(track, p.X) is { } evt)
            {
                Cursor = Hand;
                int frame = Number(evt, "Frame");
                string sound = SoundSummary(evt);
                string label = sound.Length > 0 ? $"Frame {frame} · {sound}" : $"Frame {frame}";
                return label + (frame < track.First || frame > track.Last ? " · Outside interval" : "") + " · Drag to move event";
            }
            if (IntervalDrag(track, p.X) is Drag.Start or Drag.End)
            {
                Cursor = Resize;
                return "Drag to trim the interval";
            }
            if (IntervalDrag(track, p.X) == Drag.Slide)
            {
                Cursor = Hand;
                return "Drag to move the interval";
            }
        }
        int at = At(p.X);
        if (at > Editor.PlaybackEnd && at <= Editor.Last && Editor.PredictionSegments.Count > 0)
            return $"The prediction ends at frame {Editor.PlaybackEnd}. The runner holds the last pose here.";
        if (p.Y >= Ruler && (p.Y < TracksTop || at > Editor.LastFrame))
        {
            foreach (var segment in Editor.PredictionSegments)
                if (at >= segment.Start && at <= segment.End)
                    return $"{segment.Name} · {segment.Start}–{segment.End} · Drag to review the prediction";
        }
        return "Drag to scrub · Ctrl + wheel to zoom · middle drag to pan";
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (_move == null) return;
        var p = e.GetPosition(this);
        if (_drag == Drag.None)
        {
            string hint = Hover(p);
            if (!Equals(ToolTip.GetTip(this), hint)) ToolTip.SetTip(this, hint);
            return;
        }
        if (e.Pointer.Captured != this) return;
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
            frame = Math.Min(frame, Editor.LastFrame);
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
            Editor.Edit(() =>
            {
                track.Node.SetAttributeValue("Start", _first);
                track.Node.SetAttributeValue("End", _last);
                if (_first - track.First == _last - track.Last)
                    foreach (var evt in track.Node.Elements("OnFrame"))
                        evt.SetAttributeValue("Frame", Number(evt, "Frame") + _first - track.First);
            });
            if (track.Node.Elements("OnFrame").Any(x => Number(x, "Frame") < _first || Number(x, "Frame") > _last))
                Editor.Status = "Red diamonds are outside the interval. Drag them inside to enable those events.";
        }
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        Cursor = Cursor.Default;
        _drag = Drag.None;
        _key = null;
        _track = null;
        InvalidateVisual();
    }
}
