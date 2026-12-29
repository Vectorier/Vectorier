using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Vectorier.Services.MoveVisualizer;
using static Vectorier.Services.MoveVisualizer.MovesDocument;

namespace Vectorier.ViewModels.Editor;

public sealed partial class MovesEditorViewModel
{
    private readonly Stopwatch _ghostClock = new();
    private Task _pendingLoad = Task.CompletedTask;
    private int _predictionRequest, _startTick;

    public MovePrediction? Prediction { get; private set; }
    public IReadOnlyList<(string Name, int Start, int End)> PredictionSegments { get; private set; } = [];
    public int PlaybackEnd => Prediction == null ? Last : (int)Math.Round(Prediction.End);
    public int TimelineLast => Math.Max(LastFrame, PlaybackEnd);
    public bool ShowPrediction { get; set; } = true;
    public int ReactionLimit
    {
        get;
        set
        {
            int count = Math.Clamp(value, 0, 10);
            if (field == count) return;
            field = count;
            RebuildPrediction();
        }
    } = 1;

    internal bool InRecording => Prediction != null && Playhead >= PreviewFirst && Playhead < Math.Max(Last, PlaybackEnd) + .5;
    public string? PreviewName => InRecording ? Prediction!.NameAt(Prediction.TickAt(Playhead)) : Move?.Name.LocalName;

    public string PreviewHeading
    {
        get
        {
            if (PreviewName is not { } name) return "Select a move";
            if (name == "Ragdoll" || Scrubber == null) return name;
            // The first strip follows the ruler, later moves use their own frame numbers.
            bool first = !InRecording || Playhead < Prediction!.Segments[0].End;
            int frame = first ? Frame : Prediction!.SourceFrameAt(Prediction.TickAt(Playhead));
            if (Source != null && InRecording && first)
                return $"{Source.Move.Name} → {name} · {frame}" + (_forced ? " · Forced" : "");
            return $"{name} · {frame}";
        }
    }

    public void UpdateGhost()
    {
        if (Model == null || Prediction is not { } replay || Playing || !ShowPrediction) return;
        int tick = (int)(_ghostClock.Elapsed.TotalSeconds / GameplaySession.TickSeconds) % replay.Count;
        replay.Apply(tick, Model.Ghost);
    }

    private void ClearPrediction()
    {
        ++_predictionRequest;
        Prediction = null;
        PredictionSegments = [];
        _ghostClock.Reset();
    }

    private void RebuildPrediction()
    {
        ClearPrediction();
        if (_closed || Playing || !HasPose || Move == null) { Redraw?.Invoke(); return; }
        RefreshPose();
        _pendingLoad = PredictAsync(_predictionRequest);
    }

    private async Task PredictAsync(int request)
    {
        // Let consecutive edits settle before handing the draft to the game.
        await Task.Delay(110);
        if (request != _predictionRequest || Playing || _loadingGame || Model == null || Move == null) return;
        try
        {
            var bin = await StartingBinAsync();
            if (request != _predictionRequest || Playing || _loadingGame) return;
            _usedGame = true;
            await GameplaySession.LoadAsync(project, Model.Data, Document.Data);
            if (request != _predictionRequest || Playing || _loadingGame) return;

            var session = new GameplaySession { IsPrediction = true };
            try
            {
                SpawnRunner(session, bin);
                int ticks = Math.Max(1, Number(Move, "MidFrames", 2)) + 1;
                Prediction = MovePrediction.Capture(session, PreviewFirst, Last, ticks, ReactionLimit);
                if (Source != null) Status = ContextDescription;
            }
            finally { session.Clear(); }

            PredictionSegments = Prediction.Segments.Select(segment =>
                (segment.Name, (int)Math.Floor(segment.Start), (int)Math.Ceiling(segment.End) - 1)).ToArray();
            _ghostClock.Restart();
            UpdateGhost();
            if (Previewing)
            {
                _soundTick = _startTick = Prediction.TickAt(Playhead);
                _clock.Restart();
            }
            RefreshPose();
        }
        catch (Exception ex)
        {
            if (request != _predictionRequest) return;
            ClearPrediction();
            if (Source != null) Previewing = false;
            Status = (Source == null ? "Animation only · " : "Reaction preview unavailable · ") + ex.GetBaseException().Message;
            Redraw?.Invoke();
        }
    }
}
