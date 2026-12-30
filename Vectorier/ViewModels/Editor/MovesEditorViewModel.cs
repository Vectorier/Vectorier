using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Vectorier.Gameplay.Rl;
using Vectorier.Models.Scene;
using Vectorier.Services;
using Vectorier.Services.IO;
using Vectorier.Services.Game;
using Vectorier.Services.MoveVisualizer;
using Vectorier.Services.Projects;
using Vectorier.ViewModels.ProjectManager;
using static Vectorier.Services.MoveVisualizer.MovesDocument;

namespace Vectorier.ViewModels.Editor;

public sealed partial class MovesEditorViewModel(ProjectInfo project) : ViewModelBase, IScreen
{
    internal ProjectInfo Project => project;
    public string ProjectName => project.Name;
    public string Title => $"Moves Editor - {project.Name}";
    public Size PreferredSize => new(1360, 850);
    public bool StartMaximized => false;
    System.Windows.Input.ICommand IScreen.WindowCloseCommand => BackCommand;
    private string Path => VPath.Combine(project.AnimationsFolder, "moves.xml");
    private readonly Dictionary<string, string> _files = new(StringComparer.OrdinalIgnoreCase);
    private byte[]? _original, _bin;
    private string? _file;
    private int _request;
    private Task _poseLoad = Task.CompletedTask;
    private bool _closed;

    public MovesDocument Document { get; private set; } = null!;
    public XElement Selected { get; private set; } = null!;
    public XElement Entry => Selected.AncestorsAndSelf().FirstOrDefault(x => x.Parent?.Parent == Document.Root) ?? Selected;
    private string? _testMove;
    public XElement? Move => _testMove == null ? null : Document.Moves.Element(_testMove);
    public IEnumerable<string> Files => _files.Keys.Order();
    public MoveModel? Model { get; private set; }
    public GameplaySession Game { get; } = new();
    public PlatformElement Floor { get; } = new() { X = -1000000, Y = 0, Width = 2000000, Height = 500 };
    public bool FloorEnabled
    {
        get;
        set { if (field != value) { field = value; RebuildPrediction(); } }
    } = true;
    public bool CustomSpawn
    {
        get;
        set { if (field != value) { field = value; RebuildPrediction(); } }
    }
    public Point SpawnPosition { get; private set; } = new(0, -140);
    public List<SceneElement> Platforms { get; } = new();
    public MoveScrubber? Scrubber { get; private set; }
    public double Playhead { get; private set; }
    public int LastFrame { get; private set; }
    public int Frame { get; private set; }
    public event Action? CommitField;
    public event Action? Refresh;
    public event Action? Redraw;
    [ObservableProperty] private string _status = "Opening moves.xml…";
    [ObservableProperty] private string _chain = "";
    [ObservableProperty] private bool _ready;
    [ObservableProperty] private bool _playing;
    [ObservableProperty] private bool _paused;
    [ObservableProperty] private string _saveLabel = "Save";
    [ObservableProperty] private bool _canUndo;
    [ObservableProperty] private bool _canRedo;

    public async Task OpenAsync()
    {
        if (Document != null) return;
        try
        {
            var fs = AppServices.FileSystem;
            _original = await fs.FileExistsAsync(Path) ? await fs.ReadAllBytesAsync(Path) : null;
            Document = _original == null ? EmptyMoves() : new MovesDocument(_original);
            if (_original == null) Document.MarkSaved([]);
            await LoadSoundsAsync();
            var folder = VPath.Combine(project.AnimationsFolder, "data");
            if (await fs.DirectoryExistsAsync(folder))
                foreach (var file in await fs.GetFilesAsync(folder))
                    _files.TryAdd(VPath.GetFileName(file), file);
            try { Model = MoveModel.Parse(await fs.ReadAllBytesAsync(MoveVisualizerViewModel.ModelXmlPath)); }
            catch (Exception ex) { Status = ex.Message; }
            Ready = true;
            Select(Document.Moves.Element("RunForward") ?? Document.Moves.Elements().FirstOrDefault() ?? Document.Moves);
        }
        catch (Exception ex) { Status = ex.Message; }
    }

    public void Select(XElement node) => Select(node, null);

    internal void Select(XElement node, ReactionSource? source)
    {
        string? previous = _testMove;
        bool changed = Selected != node;
        Selected = node;
        if (Entry.Parent == Document.Moves) _testMove = Entry.Name.LocalName;
        else if (Move == null) _testMove = null;
        bool sourceChanged = UpdateSource(source);
        string? file = (string?)Move?.Attribute("FileName");
        if (previous != _testMove || file != _file || _poseMove != Move)
        {
            Stop();
            _poseLoad = LoadPoseAsync(file, previous == _testMove && file == _file ? Frame : null);
        }
        else if (sourceChanged && Scrubber != null)
        {
            Scrub(PreviewFirst);
            RebuildPrediction();
        }
        else if (changed && Scrubber != null)
        {
            int target = SelectionFrame(Frame);
            if (target != Frame) Scrub(target);
        }
        SaveLabel = Document.Dirty ? "Save *" : "Save";
        CanUndo = Document.CanUndo;
        CanRedo = Document.CanRedo;
        Refresh?.Invoke();
        Redraw?.Invoke();
    }

    internal async Task PreviewTrickAsync(XElement move, ReactionSource? source)
    {
        Stop();
        Select(move, source);
        await _poseLoad;
        if (_closed || Selected != move || !HasPose || Playing || Previewing) return;
        Scrub(PreviewFirst);
        TogglePreview();
    }

    private int SelectionFrame(int current)
    {
        if (Entry != Move) return current;
        if (Selected.AncestorsAndSelf("OnFrame").FirstOrDefault() is { } key) return Number(key, "Frame");
        if (Selected.AncestorsAndSelf("Interval").FirstOrDefault() is { } interval)
        {
            int start = Number(interval, "Start");
            if (current < start || current > Number(interval, "End")) return start;
        }
        return current;
    }

    private XElement? _poseMove;
    private async Task LoadPoseAsync(string? file, int? keepFrame)
    {
        _poseMove = Move;
        int request = ++_request;
        _file = file;
        byte[]? cached = keepFrame != null ? _bin : null;
        ClearPrediction();
        Scrubber = null;
        _bin = null;
        LastFrame = Frame = 0;
        Playhead = 0;
        if (Model == null) return;
        Status = "Select a move to preview its animation.";
        if (Move == null) return;
        try
        {
            if (file == null || !_files.TryGetValue(file, out var path))
                throw new FileNotFoundException($"Animation missing from animations/data — {file}");
            var bytes = cached ?? await AppServices.FileSystem.ReadAllBytesAsync(path);
            if (request != _request) return;
            Scrubber = new MoveScrubber(Model, bytes, Move!);
            _bin = bytes;
            LastFrame = Scrubber.FrameCount - 1;
            Status = Scrubber.SupportsRunner ? $"{file}   ·   {Scrubber.FrameCount} frames"
                : $"{file} uses a different model. You can still edit its timing.";
            Scrub(keepFrame ?? SelectionFrame(PreviewFirst));
            RebuildPrediction();
        }
        catch (Exception ex) { if (request == _request) Status = ex.Message; }
    }

    public bool HasPose => Scrubber?.SupportsRunner == true;

    public int First => Move == null ? 0 : Math.Clamp(Number(Move, "FirstFrame"), 0, LastFrame);
    public int Last => Move != null && Number(Move, "EndFrame") > 0
        ? Math.Clamp(Number(Move, "EndFrame"), First, LastFrame) : LastFrame;

    public bool Loop { get; set; } = true;
    public bool Previewing { get; private set; }
    private readonly System.Diagnostics.Stopwatch _clock = new();
    private double _startFrame;

    public void TogglePreview()
    {
        if (Playing)
        {
            Paused = !Paused;
            Redraw?.Invoke();
            return;
        }
        if (Scrubber == null || Source != null && Prediction == null && _pendingLoad.IsCompleted) return;
        Previewing = !Previewing;
        if (Previewing)
        {
            _startFrame = Playhead < PreviewFirst || Playhead >= PlaybackEnd ? PreviewFirst : Playhead;
            _startTick = Prediction?.TickAt(_startFrame) ?? 0;
            _soundTick = Prediction == null ? Math.Max(0, (int)_startFrame - First) : _startTick;
            _clock.Restart();
            Pose(_startFrame);
        }
        else { StopSounds(); Pose(Playhead); }
    }

    public void TickPreview()
    {
        if (!Previewing || Move == null || Prediction == null && !_pendingLoad.IsCompleted) return;
        if (Prediction is { } replay)
        {
            int tick = _startTick + (int)(_clock.Elapsed.TotalSeconds / GameplaySession.TickSeconds);
            PlayThrough(Loop ? tick : Math.Min(tick, replay.Count - 1));
            if (tick >= replay.Count && !Loop) { Scrub(PlaybackEnd); return; }
            tick %= replay.Count;
            Pose(replay.FrameAt(tick), tick);
            return;
        }
        if (Source != null) { Stop(); return; }
        double ticks = Math.Max(1, Number(Move, "MidFrames", 2)) + 1.0;
        double frame = _startFrame + _clock.Elapsed.TotalSeconds * 60 / ticks;
        PlayThrough((int)(Loop ? frame : Math.Min(frame, Last)) - First);
        if (frame >= Last + 1)
        {
            if (!Loop) { Scrub(Last); return; }
            frame = First + (frame - First) % (Last - First + 1);
        }
        Pose(Math.Min(Last, frame));
    }

    public void Scrub(int frame)
    {
        Stop();
        Pose(frame);
    }

    private void Pose(double frame, int? tick = null)
    {
        Playhead = Math.Clamp(frame, 0, TimelineLast);
        Frame = (int)Math.Round(Playhead);
        try
        {
            if (InRecording && Prediction is { } replay)
                replay.Apply(tick ?? replay.TickAt(Playhead), Model!.Placed);
            else Scrubber?.Apply(Playhead);
        }
        catch (Exception ex)
        {
            Status = ex.Message;
            Previewing = false;
            Scrubber = null;
            _bin = null;
        }
        Redraw?.Invoke();
    }

    public void RefreshPose() => Pose(Playhead);

    public void Edit(Action action, XElement? next = null)
    {
        Stop();
        try
        {
            Document.Edit(Selected, action);
            ClearPrediction();
            Select(next ?? Selected);
            if (Scrubber != null) RebuildPrediction();
        }
        catch (Exception ex) { Status = ex.Message; }
    }

    private void PreviewEdit(Action<bool> apply)
    {
        apply(true);
        Document.RecordPreview(apply);
        CanUndo = true;
        CanRedo = false;
        RebuildPrediction();
    }

    public void ChangeSpawn(Point position)
    {
        Point old = SpawnPosition;
        if (position != old) PreviewEdit(redo => SpawnPosition = redo ? position : old);
    }

    public void EditArea(AreaElement area, Action<AreaElement> change)
    {
        Stop();
        var before = area.Clone(true);
        var after = (AreaElement)area.Clone(true);
        change(after);
        bool typeChanged = area.AreaType != after.AreaType;
        if (after.IsTrick && (typeChanged || after.ItemName != area.ItemName))
        {
            var names = EditorViewModel.ReadTrickTriggers(Document.Root.Document!);
            after.Name = names.GetValueOrDefault(after.ItemName, EditorViewModel.DefaultAreaName);
        }
        PreviewEdit(redo => area.CopyPropertiesFrom(redo ? after : before));
        if (typeChanged) Refresh?.Invoke();
        Redraw?.Invoke();
    }

    public void SetSlope(TrapezoidElement slope, int type)
    {
        if (type == slope.TrapezoidType) return;
        Stop();
        int previous = slope.TrapezoidType;
        PreviewEdit(redo => slope.TrapezoidType = redo ? type : previous);
        Redraw?.Invoke();
    }

    public void ChangePlatforms(IReadOnlyList<(SceneElement Platform, Rect? Before, Rect? After)> changes,
        IReadOnlyDictionary<TrapezoidElement, double>? bases = null)
    {
        var heights = bases?.Where(p => p.Key.BaseHeight != p.Value)
            .ToDictionary(p => p.Key, p => (Before: p.Value, After: p.Key.BaseHeight));
        var edits = changes.Where(c => c.Before != c.After ||
            c.Platform is TrapezoidElement slope && heights?.ContainsKey(slope) == true).ToArray();
        if (edits.Length == 0) return;
        var before = Platforms.ToArray();
        var after = before.ToList();
        foreach (var edit in edits)
        {
            if (edit.After == null) after.Remove(edit.Platform);
            else if (edit.Before == null) after.Add(edit.Platform);
        }
        PreviewEdit(redo =>
        {
            if (heights != null)
                foreach (var (slope, height) in heights)
                    slope.BaseHeight = redo ? height.After : height.Before;
            Platforms.Clear();
            Platforms.AddRange(redo ? after : before);
            foreach (var edit in edits)
            {
                if ((redo ? edit.After : edit.Before) is not { } rect) continue;
                edit.Platform.X = rect.X;
                edit.Platform.Y = rect.Y;
                edit.Platform.Width = rect.Width;
                edit.Platform.Height = rect.Height;
            }
        });
        if (edits.Any(e => e.Platform is AreaElement && e.Before != null && e.After != null))
            Refresh?.Invoke();
    }

    public void SetValues(XElement node, params (string Name, object? Value)[] fields)
    {
        Edit(() =>
        {
            foreach (var (name, value) in fields) node.SetAttributeValue(name, value);
        });
    }

    public void Add(XElement parent, string name)
    {
        try
        {
            int frame = name == "OnFrame" && parent.Name == "Interval"
                ? Math.Clamp(Frame, Number(parent, "Start"), Math.Max(Number(parent, "Start"), Number(parent, "End"))) : Math.Min(Frame, LastFrame);
            var node = Document.Create(parent, name, frame, LastFrame, (string?)Move?.Attribute("FileName") ?? Files.FirstOrDefault());
            Edit(() =>
            {
                if (IsEvent(parent) && node.Name.LocalName is not ("Sound" or "Reactions"))
                {
                    if (parent.Element("Reactions") == null) parent.Add(new XElement("Reactions"));
                    parent = parent.Element("Reactions")!;
                }
                parent.Add(node);
            }, node);
        }
        catch (Exception ex) { Status = ex.Message; }
    }

    public void Rename(string name)
    {
        var node = Selected;
        if (name == node.Name.LocalName || node == Document.Root) return;
        Edit(() =>
        {
            XName target = XmlConvert.VerifyNCName(name.Trim());
            if (node.Parent == Document.Moves)
            {
                if (Document.Moves.Element(target) != null) throw new InvalidDataException("Move already exists.");
                foreach (var parts in Document.Moves.Elements().Attributes("Parts"))
                    parts.Value = string.Join("|", parts.Value.Split('|').Select(x => x == node.Name.LocalName ? target.LocalName : x));
                foreach (var reaction in Document.Root.Descendants(node.Name).Where(IsReaction).ToArray())
                    reaction.Name = target;
            }
            node.Name = target;
        });
    }

    internal async Task SelectTrickAsync(XAttribute itemName)
    {
        try
        {
            var shop = new ShopService(AppServices.FileSystem, project);
            var localization = new LocalizationService(AppServices.FileSystem, project);
            await shop.LoadAsync();
            await localization.LoadAsync();
            var tricks = TrickInfo.Load(project, shop, localization, shopImages: true);
            await AppServices.Dialogs.ShowAsync(new TrickPickerDialogViewModel(tricks, itemName.Value,
                name => SetField(itemName, name ?? ""), "Click a trick to set Item Name. Click it again to clear it."));
        }
        catch (Exception ex)
        {
            Status = ex.GetBaseException().Message;
        }
    }

    public void SetField(XAttribute attribute, string value)
    {
        var node = attribute.Parent!;
        Edit(() =>
        {
            XmlConvert.VerifyXmlChars(value);
            if (attribute.Name == "Name" && node.Parent?.Name.LocalName is "EventGroups" or "ReactionGroups")
            {
                if (string.IsNullOrWhiteSpace(value) || value.Contains('|') ||
                    node.Parent.Elements().Any(sibling => sibling != node && (string?)sibling.Attribute("Name") == value))
                    throw new InvalidDataException("Choose a unique group name without |.");
                bool events = node.Parent.Name == "EventGroups";
                foreach (var link in Document.Root.Descendants().Attributes("Groups"))
                    if ((link.Parent!.Name == "Interval") == events)
                        link.Value = string.Join("|", link.Value.Split('|').Select(x => x == attribute.Value ? value : x));
            }
            attribute.Value = value;
        });
    }

    public void Duplicate()
    {
        var node = Selected;
        if (node.Parent == null) return;
        var copy = new XElement(node);
        if (node.Parent == Document.Moves)
        {
            string name = node.Name.LocalName + "Copy";
            while (Document.Moves.Element(name) != null) name += "2";
            foreach (var reaction in copy.Descendants(node.Name).Where(IsReaction).ToArray()) reaction.Name = name;
            copy.Name = name;
        }
        if (node.Parent.Name.LocalName is "EventGroups" or "ReactionGroups")
        {
            string name = (string?)copy.Attribute("Name") + "Copy";
            while (node.Parent.Elements().Any(x => (string?)x.Attribute("Name") == name)) name += "2";
            copy.SetAttributeValue("Name", name);
        }
        Edit(() => node.AddAfterSelf(copy), copy);
    }

    public void Reorder(bool down)
    {
        var node = Selected;
        var sibling = down ? node.ElementsAfterSelf().FirstOrDefault() : node.ElementsBeforeSelf().LastOrDefault();
        if (sibling == null) return;
        Edit(() =>
        {
            node.Remove();
            if (down) sibling.AddAfterSelf(node);
            else sibling.AddBeforeSelf(node);
        });
    }

    [RelayCommand] private void Undo() => Restore(false);
    [RelayCommand] private void Redo() => Restore(true);

    partial void OnPausedChanged(bool value)
    {
        if (!value && Playing) Game.ResumeClock();
    }

    private void Restore(bool redo)
    {
        if (!Ready) return;
        Stop();
        ClearPrediction();
        Select(Document.Restore(Selected, redo));
        if (Scrubber != null) RebuildPrediction();
    }

    [RelayCommand]
    private async Task Save()
    {
        CommitField?.Invoke();
        await WriteAsync();
    }

    private async Task<bool> WriteAsync()
    {
        if (!Ready) return false;
        if (!Document.Dirty) return true;
        Ready = false;
        try
        {
            Document.Validate();
            var fs = AppServices.FileSystem;
            var bytes = Document.Data;
            if (_original == null ? await fs.FileExistsAsync(Path) : !(await fs.ReadAllBytesAsync(Path)).AsSpan().SequenceEqual(_original))
                throw new IOException("moves.xml changed on disk. Reopen it before saving.");
            if (_original == null) await fs.CreateDirectoryAsync(project.AnimationsFolder);
            await fs.WriteAllBytesAsync(Path, bytes);
            _original = bytes;
            Document.MarkSaved(bytes);
            SaveLabel = "Save";
            Status = "Saved animations/moves.xml";
            return true;
        }
        catch (Exception ex)
        {
            await AppServices.Dialogs.ShowMessageAsync("Save moves.xml", ex.Message, MessageKind.Error);
            return false;
        }
        finally { Ready = true; }
    }

    public async Task<bool> CanCloseAsync()
    {
        CommitField?.Invoke();
        if (_loadingGame) return false;
        await _pendingLoad;
        if (Document == null || !Document.Dirty) return true;
        if (!Ready) return false;
        return await AppServices.Dialogs.AskSaveChangesAsync("moves.xml") switch
        {
            SaveChoice.Save => await WriteAsync(),
            SaveChoice.DontSave => true,
            _ => false
        };
    }

    [RelayCommand]
    private async Task Back()
    {
        if (await CanCloseAsync() && AppServices.Shell.CurrentScreen == this)
            AppServices.Shell.Show(new ProjectManagerViewModel(project, "Animations"));
    }

    public void OnClosed()
    {
        _closed = true;
        ++_request;
        ClearPrediction();
        Stop();
        if (_usedGame) GameHost.Current.ReleaseProjectData();
    }

    private bool _usedGame, _loadingGame;
    private Gameplay.Animation.ReactionTrace? _trace;
    private string? _lastMove;

    public async Task PlayAsync()
    {
        if (!Ready || Model == null || !HasPose) return;
        Stop();
        ++_predictionRequest;
        Ready = false;
        _usedGame = _loadingGame = true;
        Status = "Loading gameplay…";
        try
        {
            Document.Validate();
            await GameplaySession.LoadAsync(project, Model.Data, Document.Data);
            if (_closed) return;
            _trace = null;
            Game.PreviewSound = name => _ = PreviewSoundAsync(name);
            var bin = await StartingBinAsync();
            if (_closed) return;
            SpawnRunner(Game, bin);
            _trace = Game.LastReaction;
            Playing = true;
            _lastMove = Game.MoveName;
            Chain = Source == null ? _lastMove ?? "" : $"{Source.Move.Name} → {_lastMove}";
            Status = Source == null ? "Playing with controls" : ContextDescription;
            Redraw?.Invoke();
        }
        catch (Exception ex) { Stop(); Status = ex.GetBaseException().Message; }
        finally
        {
            _loadingGame = false;
            Ready = true;
            if (!Playing && Prediction == null) RebuildPrediction();
        }
    }

    public void Advance(bool step = false)
    {
        if (!Playing || (Paused && !step)) return;
        try
        {
            if (step) Game.Tick();
            else Game.Advance();
            if (Game.LastReaction is { } trace && trace != _trace)
            {
                _trace = trace;
                var source = trace.Event?.Param;
                string eventName = source?.XmlName ?? trace.EventType.ToString();
                if (eventName == "OnArea") eventName = "Area";
                string reason = $"{source?.EventGroup} {eventName} {source?.XmlAttributes}".Trim();
                Status = $"{trace.FromMove} · {trace.FromFrame}    {reason}    →    {trace.Reaction.Name} · {trace.Reaction.FirstFrame}";
            }
            string? name = Game.IsDead ? "Death" : Game.MoveName;
            if (name != null && name != _lastMove)
            {
                Chain = string.Join(" → ", Chain.Split(" → ").TakeLast(4).Append(name));
                _lastMove = name;
                if (Game.IsDead) Status = Chain + "   ·   Physics";
            }
            Redraw?.Invoke();
        }
        catch (Exception ex) { Stop(); Status = ex.GetBaseException().Message; }
    }

    public void Press(KeyboardKey key)
    {
        if (!Playing) return;
        try { Game.Press(key); }
        catch (Exception ex) { Stop(); Status = ex.GetBaseException().Message; }
    }

    public void Stop()
    {
        StopSounds();
        if (Previewing)
        {
            Previewing = false;
            Pose(Playhead);
        }
        if (!Playing && Game.LastSpawn == null) return;
        Game.Clear();
        if (_file != null) Status = $"{_file}   ·   {LastFrame + 1} frames";
        Paused = Playing = false;
        Chain = "";
        if (!_closed && Prediction == null && !_loadingGame) RebuildPrediction();
        else Redraw?.Invoke();
    }
}
