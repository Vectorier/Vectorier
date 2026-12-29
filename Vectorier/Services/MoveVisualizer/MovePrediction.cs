using System;
using System.Collections.Generic;
using System.Numerics;
using Vectorier.Gameplay.Audio;
using Vectorier.Services.Assets;

namespace Vectorier.Services.MoveVisualizer;

public readonly record struct PredictionSegment(string Name, double Start, double End);

// Keep the poses, not a second running game. Both the playhead and the ghost read this take.
public sealed class MovePrediction
{
    private const int MaxTicks = 60 * 30;
    private const int RagdollTicks = 60 * 2;

    private readonly record struct Node(Vector3 Start, Vector3 End);
    private readonly record struct Pose(string Name, int SourceFrame, Node[] Nodes, MoveDebug Debug);
    private readonly List<Pose> _poses = [];
    private readonly List<PredictionSegment> _segments = [];
    private readonly List<double> _frames = [];

    private MovePrediction() { }

    public int Count => _poses.Count;
    public double End => _frames[^1];
    public IReadOnlyList<PredictionSegment> Segments => _segments;
    public string NameAt(int tick) => _poses[tick].Name;
    public int SourceFrameAt(int tick) => _poses[tick].SourceFrame;
    internal MoveDebug DebugAt(int tick) => _poses[tick].Debug;
    public double FrameAt(int tick) => _frames[tick];
    public Vector3 PositionAt(int tick, int nodeIndex) => _poses[tick].Nodes[nodeIndex].Start;

    public int TickAt(double frame)
    {
        if (frame <= _frames[0]) return 0;
        if (frame >= End) return Count - 1;
        int index = _frames.BinarySearch(frame);
        if (index >= 0) return index;
        index = ~index;
        return frame - _frames[index - 1] < _frames[index] - frame ? index - 1 : index;
    }

    public void Apply(int tick, ModelView target)
    {
        var pose = _poses[tick].Nodes;
        var nodes = target.Object.NodesAll;
        for (int i = 0; i < pose.Length; i++)
            nodes[i].Set(pose[i].Start, pose[i].End);
    }

    public static MovePrediction Capture(GameplaySession game, int first, int last, int ticksPerFrame, int chainCount)
    {
        var replay = new MovePrediction();
        var mixer = GameAudio.Mixer;
        bool silent = mixer.SuppressPlayback;
        try
        {
            mixer.SuppressPlayback = true;
            replay.Record(game, first, last, Math.Max(1, ticksPerFrame), chainCount);
            return replay;
        }
        finally { mixer.SuppressPlayback = silent; }
    }

    private void Record(GameplaySession game, int first, int last, int ticksPerFrame, int chainCount)
    {
        string name = game.MoveName ?? throw new InvalidOperationException("The runner could not start this move.");
        int start = first;
        int deathTick = -1;
        int frameTick = 0;
        bool customSpawn = game.LastSpawn?.RestPose == true;
        Save(game, name);

        while (Count < MaxTicks)
        {
            var previous = game.LastReaction;
            game.Tick();
            if (deathTick < 0)
            {
                string? next = game.IsDead ? "Ragdoll" : game.MoveName;
                if (next == null) break;

                // A move returning to itself (RunForward, for example) ends one pass.
                if (next == name)
                {
                    int source = _poses[^1].SourceFrame;
                    if (game.CurrentFrame < source || game.LastReaction != previous && game.LastReaction?.Reaction.Name == name)
                        break;

                    // The first frame includes two blend frames. Later frames take one buffer each.
                    if (game.CurrentFrame != source) frameTick = Count;
                    else if (Count - frameTick > 3L * game.TicksPerFrame) break;
                }
                else
                {
                    frameTick = Count;
                    if (_segments.Count >= chainCount) break;
                    start = FinishSegment(name, start, ticksPerFrame, customSpawn ? int.MaxValue : last);
                    name = next;
                    if (game.IsDead) deathTick = Count;
                }
            }
            Save(game, name);
            if (deathTick >= 0 && Count - deathTick >= RagdollTicks) break;
        }
        FinishSegment(name, start, ticksPerFrame, customSpawn ? int.MaxValue : last);
    }

    private void Save(GameplaySession game, string name)
    {
        var nodes = game.Character!.NodesAll;
        var pose = new Node[nodes.Count];
        for (int i = 0; i < nodes.Count; i++)
            pose[i] = new Node(nodes[i].Start, nodes[i].End);
        _poses.Add(new Pose(name, game.CurrentFrame, pose, game.DebugState));
    }

    // Reactions can land between frames. Give each one its own strip on the selected move's time scale.
    private int FinishSegment(string name, int start, int ticksPerFrame, int last)
    {
        int count = Count - _frames.Count;
        int ticks = _segments.Count == 0 ? count - 1 : count;
        int length = Math.Max(1, (int)Math.Ceiling((double)ticks / ticksPerFrame));
        if (_segments.Count == 0) length = Math.Min(length, last - start + 1);
        _segments.Add(new PredictionSegment(name, start, start + length));
        // Even a one-frame collision can have several distinct poses before the next move.
        double span = length == 1 ? 0.49 : length - 1;
        for (int i = 0; i < count; i++)
            _frames.Add(start + i * span / Math.Max(1, count - 1));
        return start + length;
    }
}
