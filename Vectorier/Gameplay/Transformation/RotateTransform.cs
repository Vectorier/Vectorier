#nullable disable warnings
using System;
using System.Numerics;
using System.Xml;
using Vectorier.Gameplay.Runners;
using Vectorier.Gameplay.Utilities;

namespace Vectorier.Gameplay.Transformation;

public class RotateTransform : TransformPrototype
{
    private int _frames;

    private int _currentFrame;

    private float _angle;
    private Vector2 _anchor;

    public int StartFrame { get; set; }

    public override int Frames => _frames;

    public RotateTransform()
    {
        _Type = Type.Rotate;
    }

    public static RotateTransform Create(XmlNode node)
    {
        if (node == null)
            return null;
        RotateTransform rotate = new RotateTransform();
        rotate.Parse(node);

        return rotate;
    }

    public override void Parse(XmlNode node)
    {
        _frames = node.Attributes["Frames"].ParseInt();
        _angle = node.Attributes["Angle"].ParseFloat();
        var anchor = node.Attributes["Anchor"]?.Value.Split('|');
        if (anchor is { Length: 2 })
            _anchor = new Vector2(ParseAnchor(anchor[0]), ParseAnchor(anchor[1]));
    }

    private static float ParseAnchor(string value) =>
        float.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float number)
            ? number : 0;

    public override bool Iteration()
    {
        if (_Runner == null || _Pause || _frames <= 0)
            return false;

        int frame = _currentFrame++ - StartFrame;
        if (frame < 0)
            return true;

        float step = _angle / _frames;
        if (_Runner is VisualRunner visual && step != 0)
        {
            if (_anchor != Vector2.Zero)
            {
                var from = Matrix.Rotation(step * frame * MathF.PI / 180).TransformPoint(_anchor.X, _anchor.Y);
                var to = Matrix.Rotation(step * (frame + 1) * MathF.PI / 180).TransformPoint(_anchor.X, _anchor.Y);
                visual.Move(from - to);
            }
            visual.TransformRotate(step);
        }
        else if (step != 0)
        {
            _Runner.TransformRotate(step);
        }

        _Pause = frame + 1 == _frames;
        return !_Pause;
    }

    public override void CalcDelta()
    {
    }

    public override void Reset()
    {
        base.Reset();
        _currentFrame = 0;
    }

    public override TransformPrototype Clone() => new RotateTransform
    {
        _frames = _frames,
        _angle = _angle,
        _anchor = _anchor,
        StartFrame = StartFrame,
    };
}
