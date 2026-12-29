using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Xml.Linq;
using Vectorier.Models.Scene;
using Vectorier.Services;
using Vectorier.Services.MoveVisualizer;
using static Vectorier.Services.MoveVisualizer.MovesDocument;

namespace Vectorier.ViewModels.Editor;

public sealed partial class MovesEditorViewModel
{
    private bool _forced;
    private int _cue;
    private byte[]? _sourceData;
    private XElement? _sourceTarget;
    private ReactionSource[] _sources = [];
    internal ReactionSource? Source { get; private set; }
    public int PreviewFirst => Source == null || Source.First < 0 ? First : Math.Clamp(Source.First, 0, Last);

    private string ContextDescription => $"{Source!.Move.Name} → {Move!.Name} · Frame {PreviewFirst}   ·   " +
        (_forced ? $"Forced at frame {_cue} because the event didn’t select this reaction." : "Started naturally in the preview scene");

    internal ReactionSource[] SourcesFor(XElement target)
    {
        if (_sourceData != Document.Data || _sourceTarget != target)
        {
            _sourceTarget = target;
            _sourceData = Document.Data;
            _sources = ReactionSource.Find(Document, target).ToArray();
        }
        return _sources;
    }

    private bool UpdateSource(ReactionSource? source)
    {
        if (source == null && Source != null && Move != null && Source.Reaction.Document == Move.Document &&
            SourcesFor(Move).Contains(Source)) return false;
        if (Source == source) return false;
        Source = source;
        if (source == null) return true;
        int start = Math.Max(Number(source.Move, "FirstFrame"), source.Start);
        _cue = source.Event.Name.LocalName switch
        {
            "OnEnd" => source.End,
            "OnFrame" => Number(source.Event, "Frame"),
            _ => _poseMove == source.Move && Frame >= start && Frame <= source.End ? Frame : start
        };
        return true;
    }

    internal void ChangeSource(ReactionSource? source)
    {
        if (source == Source || !Ready || Playing) return;
        Stop();
        if (source == null) Source = null;
        else UpdateSource(source);
        if (Scrubber == null) return;
        Status = source == null ? $"{_file}   ·   {Scrubber.FrameCount} frames" : $"Replaying {source.Move.Name}…";
        Scrub(PreviewFirst);
        RebuildPrediction();
    }

    private async Task<byte[]> StartingBinAsync()
    {
        if (Source == null) return _bin!;
        var file = (string?)Source.Move.Attribute("FileName");
        if (file == null || !_files.TryGetValue(file, out string? path))
            throw new FileNotFoundException($"Animation missing from animations/data — {file}");
        return await AppServices.FileSystem.ReadAllBytesAsync(path);
    }

    private void SpawnRunner(GameplaySession game, byte[] bin)
    {
        var move = Source?.Move ?? Move!;
        int first = Number(move, "FirstFrame");
        int count = bin.Length < 4 ? 0 : BitConverter.ToInt32(bin);
        if (first < 0 || first >= count) throw new InvalidDataException($"FirstFrame must be between 0 and {count - 1}.");
        // Place the animated pose at the marker so DetectorV starts clear of the floor.
        Model!.UsePose(MoveModel.ReadFrame(bin, first));
        game.StartPose = Model.GamePose;
        var position = CustomSpawn ? SpawnPosition : default;
        var spawn = new GameplaySpawn(new((float)position.X, (float)position.Y), move.Name.LocalName + "|-1",
            CustomSpawn ? "NPivot" : "DetectorH");
        SceneElement[] course = FloorEnabled ? [Floor, .. Platforms] : [.. Platforms];
        void Start() => game.Spawn(spawn, _ => [], course);
        Start();
        _forced = false;
        if (Source != null)
        {
            if (Source.First > Last || _cue < Source.Start || _cue > Source.End)
                throw new InvalidDataException("The reaction starts outside its move or event interval.");
            _forced = !game.EnterReaction(Source, Start, _cue);
        }
        if (game.Character is { } runner) runner.IsVisible = true;
    }
}
