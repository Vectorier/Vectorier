using System;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Xml.Linq;
using Vectorier.Gameplay.Animation;

namespace Vectorier.Services.MoveVisualizer;

/// <summary>One move in level space, before reactions or collisions can change its course.</summary>
public sealed class MoveScrubber
{
    private readonly MoveModel _model;
    private readonly XElement _move;
    private readonly Vector3[][] _frames;
    private readonly Vector3[] _offsets;
    private readonly Vector3[] _pose;
    private readonly int _detector, _com;
    private Vector3 _origin;
    private Motion? _last;

    private readonly record struct Motion(int First, int Pivot, bool Bound, Vector3 Velocity, float Gravity);

    public int FrameCount => _frames.Length;
    public bool SupportsRunner { get; }

    public MoveScrubber(MoveModel model, byte[] bin, XElement move)
    {
        _model = model;
        _move = move;
        CheckSizes(bin);
        _frames = AnimationBinaryParser.Parse(bin).Data;
        _offsets = new Vector3[FrameCount];
        _pose = new Vector3[model.NodeCount];
        _detector = Index("DetectorH", 0);
        _com = Index("COM", 0);

        // Door and cutscene clips animate a different set of nodes.
        int lastRequired = 0;
        foreach (string name in new[] { "NPivot", "DetectorH", "DetectorV", "COM", "Camera" })
        {
            if (!model.TryGetNodeIndex(name, out int index)) return;
            lastRequired = Math.Max(lastRequired, index);
        }
        SupportsRunner = Array.TrueForAll(_frames, frame => frame.Length > lastRequired);
    }

    // Reject incomplete imports before the game parser allocates arrays from their counts.
    private static void CheckSizes(ReadOnlySpan<byte> data)
    {
        if (!BinaryPrimitives.TryReadInt32LittleEndian(data, out int count) || count <= 0 || count > (data.Length - 4) / 17)
            throw new InvalidDataException("Invalid animation frame count.");
        data = data[4..];
        for (int i = 0; i < count; i++)
        {
            if (data.Length < 5) throw new InvalidDataException($"Missing animation frame {i}.");
            int nodes = BinaryPrimitives.ReadInt32LittleEndian(data[1..]);
            if (nodes <= 0 || nodes > (data.Length - 5) / 12)
                throw new InvalidDataException($"Invalid node count at frame {i}.");
            data = data[(5 + nodes * 12)..];
        }
    }

    private int Index(string name, int fallback) => _model.TryGetNodeIndex(name, out int index) ? index : fallback;

    private float Value(string name) =>
        float.TryParse((string?)_move.Attribute(name), NumberStyles.Float, CultureInfo.InvariantCulture, out float n)
        && float.IsFinite(n) ? n : 0;

    private Vector3 Node(int frame, int index)
    {
        var key = _frames[frame];
        if (index < key.Length) return key[index];
        int anchor = _com < key.Length ? _com : 0;
        var rest = _model.Placed.RestPose;
        return rest[index] + (key[anchor] - rest[anchor]);
    }

    private void Prepare(Vector3? velocity = null, float gravity = 0)
    {
        int first = Math.Clamp(MovesDocument.Number(_move, "FirstFrame"), 0, FrameCount - 1);
        bool bound = velocity.HasValue || MovesDocument.Number(_move, "Binding") > 0;
        var motion = new Motion(first, Index((string?)_move.Attribute("PivotNode") ?? "NPivot", _com), bound,
            velocity ?? new Vector3(Value("VelocityX"), Value("VelocityY"), 0),
            velocity.HasValue ? gravity : Value("Gravity"));
        if (_last == motion) return;
        _last = motion;

        var pivot = Node(first, motion.Pivot);
        _origin = (pivot - Node(first, _detector)) - pivot;
        Array.Clear(_offsets);
        if (!bound) return;

        // Same order as ControllerAnimations.VelocityPoint. The first key already takes one step.
        var target = pivot + _origin;
        var step = motion.Velocity;
        for (int i = first; i < FrameCount; i++)
        {
            target += step;
            _offsets[i] = target - (Node(i, motion.Pivot) + _origin);
            step.Y += motion.Gravity;
        }
    }

    public Vector3 Position(int frame, string nodeName)
    {
        Prepare();
        return Sample(frame, Index(nodeName, _com));
    }

    public Vector3 Position(int frame, string nodeName, Vector3 velocity, float gravity)
    {
        Prepare(velocity, gravity);
        return Sample(frame, Index(nodeName, _com));
    }

    private Vector3 Sample(int frame, int index)
    {
        int key = Math.Clamp(frame, 0, FrameCount - 1);
        return Node(key, index) + _origin + _offsets[key];
    }

    public void Apply(int frame)
    {
        Prepare();
        Place(frame);
    }

    public void Apply(int frame, Vector3 velocity, float gravity)
    {
        Prepare(velocity, gravity);
        Place(frame);
    }

    public void Apply(double frame)
    {
        Prepare();
        Place(frame);
    }

    private void Place(double frame)
    {
        frame = Math.Clamp(frame, 0, FrameCount - 1);
        int key = (int)frame;
        float t = (float)(frame - key);
        for (int i = 0; i < _pose.Length; i++)
        {
            var point = Sample(key, i);
            _pose[i] = t == 0 ? point : Vector3.Lerp(point, Sample(key + 1, i), t);
        }
        _model.Placed.Set(_pose);
    }
}
