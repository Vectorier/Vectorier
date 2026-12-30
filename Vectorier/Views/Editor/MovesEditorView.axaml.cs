using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Vectorier.Controls;
using Vectorier.Gameplay.Rl;
using Vectorier.Services;
using Vectorier.ViewModels.Editor;
using static Vectorier.Services.MoveVisualizer.MovesDocument;

namespace Vectorier.Views.Editor;

public partial class MovesEditorView : UserControl
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private MovesEditorViewModel Vm => (MovesEditorViewModel)DataContext!;
    private readonly Stack<XElement> _history = new();
    private XElement[] _entries = [];
    private XElement? _shown;
    private Services.MoveVisualizer.MovesDocument? _shownDocument;
    private bool _sceneFocused;
    private bool _playbackKeyDown, _restartKeyDown;
    private string _section = "Moves";
    private bool _refreshing;
    private bool _active;
    private Window? _window;

    public MovesEditorView()
    {
        InitializeComponent();
        Preview.NodeOverlay = NodeOverlay;
        SizeChanged += (_, _) => UpdateLayoutForSize();
        Stage.SizeChanged += (_, _) =>
        {
            PlayLabel.IsVisible = Stage.Bounds.Width >= 400;
            IntervalLabel.IsVisible = Stage.Bounds.Width >= 350;
        };
        LibraryTab.IsCheckedChanged += (_, _) => ShowPanels();
        Loaded += async (_, _) =>
        {
            _active = true;
            _window = TopLevel.GetTopLevel(this) as Window;
            if (_window != null) _window.Deactivated += CancelInput;
            Vm.CommitField += CommitField;
            Vm.Refresh += Refresh;
            Vm.Redraw += Redraw;
            await Vm.OpenAsync();
        };
        Unloaded += (_, _) =>
        {
            _active = false;
            if (_window != null) _window.Deactivated -= CancelInput;
            _window = null;
            CancelInput(null, EventArgs.Empty);
            _timer.Stop();
            if (DataContext is not MovesEditorViewModel vm) return;
            vm.CommitField -= CommitField;
            vm.Refresh -= Refresh;
            vm.Redraw -= Redraw;
        };
        _timer.Tick += (_, _) =>
        {
            if (Vm.Playing) Vm.Advance();
            else
            {
                Vm.TickPreview();
                if (Vm.ShowPrediction && Vm.Prediction != null)
                {
                    Vm.UpdateGhost();
                    Preview.InvalidateVisual();
                }
            }
        };
        AddHandler(KeyDownEvent, KeyPressed, RoutingStrategies.Tunnel);
        Predict.IsCheckedChanged += (_, _) =>
        {
            if (!_active) return;
            Vm.ShowPrediction = Predict.IsChecked == true;
            Redraw();
        };
        SetupNumber(ReactionCount, () => Vm.ReactionLimit, n => Vm.ReactionLimit = n);
        SetupNumber(RangeStart, () => Vm.First, n => SetRange(true, n));
        SetupNumber(RangeEnd, () => Vm.Last, n => SetRange(false, n));
        Play.Click += async (_, _) => await TestAsync();
        Pause.Click += (_, _) => Toggle();
        Start.Click += (_, _) => Toggle();
        Stop.Click += (_, _) => Vm.Stop();
        Previous.Click += (_, _) => Vm.Scrub(Vm.Frame - 1);
        Step.Click += (_, _) => StepFrame();
        Loop.IsCheckedChanged += (_, _) => Vm.Loop = Loop.IsChecked == true;
        bool updatingViewport = false;
        Timeline.ViewportChanged += () =>
        {
            updatingViewport = true;
            TimelineZoom.Value = Timeline.ZoomLevel;
            TimelineZoom.IsEnabled = Vm.TimelineLast > 2;
            TimelineScroll.Maximum = Timeline.MaxOffset;
            TimelineScroll.ViewportSize = TimelineScroll.LargeChange = Timeline.VisibleFrames;
            TimelineScroll.Value = Timeline.Offset;
            updatingViewport = false;
        };
        TimelineZoom.ValueChanged += (_, _) =>
        {
            if (!updatingViewport && _active && Vm.Ready) Timeline.ZoomLevel = TimelineZoom.Value;
        };
        TimelineScroll.ValueChanged += (_, _) =>
        {
            if (!updatingViewport && _active && Vm.Ready) Timeline.Offset = TimelineScroll.Value;
        };
        Fit.Click += (_, _) => Timeline.Zoom(0);
        AddInterval.Click += (_, _) => { if (Vm.Move != null) Vm.Add(Vm.Move, "Interval"); };
        Motion.IsCheckedChanged += (_, _) => ChangeTool();
        Detectors.IsCheckedChanged += (_, _) => ChangeTool();
        Pose.IsCheckedChanged += (_, _) => ChangeTool();
        AddPlatform.Click += (_, _) => Preview.AddPlatform();
        AddTrapezoid.Click += (_, _) => Preview.AddTrapezoid();
        FitView.Click += (_, _) => Preview.FitView();
        FindRunner.Click += (_, _) => Preview.FrameRunner();
        Preview.SelectionChanged += SceneSelectionChanged;
        Preview.GotFocus += (_, _) => _sceneFocused = true;
        Timeline.GotFocus += (_, _) => _sceneFocused = false;
        Library.GotFocus += (_, _) => _sceneFocused = false;
        Inspector.GotFocus += (_, _) => _sceneFocused = false;
        AddArea.Click += (_, _) => Preview.AddArea();
        CutScene.Click += (_, _) => { Preview.CopyPlatforms(); Preview.RemovePlatform(); };
        CopyScene.Click += (_, _) => { Preview.CopyPlatforms(); Redraw(); };
        PasteScene.Click += (_, _) => Preview.PastePlatforms();
        AllScene.Click += (_, _) => Preview.SelectAllPlatforms();
        FindEntry.Click += (_, _) => FindInLibrary();
        Credits.Click += async (_, _) => await EditorView.ShowCreditsAsync();
        GitHub.Click += async (_, _) => await EditorView.OpenGitHubAsync(this);
        Updates.Click += async (_, _) => await UpdateChecker.CheckNowAsync();
        FloorToggle.Click += (_, _) =>
        {
            Vm.Stop();
            Vm.FloorEnabled = FloorToggle.IsChecked == true;
            Redraw();
        };
        SpawnToggle.Click += (_, _) =>
        {
            Vm.Stop();
            Preview.Deselect();
            Vm.CustomSpawn = SpawnToggle.IsChecked == true;
            if (Vm.CustomSpawn) Preview.RevealSpawn();
            Redraw();
        };
        Nodes.IsCheckedChanged += (_, _) => SetNodes(false);
        AddHandler(KeyUpEvent, (_, e) =>
        {
            if (e.Key is Key.LeftShift or Key.RightShift && Preview.IsDragging)
                Preview.MoveHandle(e.KeyModifiers.HasFlag(KeyModifiers.Shift));
            if (e.Key == Key.R) _restartKeyDown = false;
            if (e.Key != Key.Space || !_playbackKeyDown) return;
            _playbackKeyDown = false;
            if (!Preview.IsDragging) Toggle();
            e.Handled = true;
        }, RoutingStrategies.Tunnel, true);
        MovesTab.IsCheckedChanged += (_, _) => Switch("Moves", MovesTab);
        EventsTab.IsCheckedChanged += (_, _) => Switch("EventGroups", EventsTab);
        ReactionsTab.IsCheckedChanged += (_, _) => Switch("ReactionGroups", ReactionsTab);
        Search.TextChanged += (_, _) => { if (!_refreshing && _active && Vm.Ready) FillEntries(); };
        Search.KeyDown += (_, e) =>
        {
            if (!_active || !Vm.Ready) return;
            if (e.Key == Key.Escape) Search.Text = "";
            else if (e.Key == Key.Enter && _entries.Length > 0)
            {
                _history.Clear();
                Vm.Select(_entries[0]);
                InspectorTab.IsChecked = true;
                Preview.Focus();
            }
            else return;
            e.Handled = true;
        };
        Entries.AddHandler(PointerPressedEvent, EntryPressed, RoutingStrategies.Tunnel);
        Entries.SelectionChanged += (_, _) =>
        {
            if (_refreshing || Entries.SelectedIndex < 0) return;
            _history.Clear();
            Vm.Select(_entries[Entries.SelectedIndex]);
        };
        NewEntry.Click += async (_, _) => await CreateEntry();
        Back.Click += (_, _) => NavigateBack();
        SourceSearch.TextChanged += (_, _) =>
        {
            if (SourcePanel.IsVisible && SourceSearch.IsVisible) ShowPreviousMoves();
        };
        ToMove.Click += (_, _) => { if (Vm.Move != null) Open(Vm.Move); };
        Copy.Click += (_, _) => DuplicateSelected();
        Remove.Click += async (_, _) => await DeleteSelected();
        Up.Click += (_, _) => Vm.Reorder(false);
        Down.Click += (_, _) => Vm.Reorder(true);
    }

    private void SetupNumber(TextBox box, Func<int> read, Action<int> write)
    {
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) box.Text = read().ToString();
            if (e.Key is Key.Enter or Key.Escape) Preview.Focus();
        };
        box.LostFocus += (_, _) =>
        {
            if (!_active || _refreshing) return;
            if (int.TryParse(box.Text, out int n) && n != read()) write(n);
            box.Text = read().ToString();
        };
    }

    private void SetRange(bool start, int value)
    {
        if (Vm.Move is not { } move || Vm.Scrubber == null) return;
        int frame = start ? Math.Clamp(value, 0, Vm.Last) : Math.Clamp(value, Math.Max(1, Vm.First), Math.Max(1, Vm.LastFrame));
        if (frame == (start ? Vm.First : Vm.Last)) return;
        Vm.SetValues(move, (start ? "FirstFrame" : "EndFrame", frame));
        Vm.Scrub(Math.Clamp(Vm.Frame, Vm.First, Vm.Last));
    }

    private void UpdateLayoutForSize()
    {
        ProjectLabel.IsVisible = Bounds.Width >= 1260;
        ReturnLabel.IsVisible = Bounds.Width >= 1060;

        // Share the side panel on small windows so the canvas stays usable.
        bool narrow = Bounds.Width < 1050;
        var columns = Workspace.ColumnDefinitions;
        columns[0].MinWidth = narrow ? 0 : 225;
        // Keep both splitters from squeezing the playback tools after a resize.
        double extra = Math.Max(0, Bounds.Width - 1000) / 2;
        columns[0].MaxWidth = narrow ? 0 : 300 + extra;
        columns[1].Width = new GridLength(narrow ? 0 : 4);
        columns[4].MaxWidth = narrow ? Math.Max(columns[4].MinWidth, Bounds.Width - 336) : 380 + extra;
        LibrarySplitter.IsVisible = !narrow;
        LibraryTab.IsVisible = narrow;
        if (!narrow) InspectorTab.IsChecked = true;
        Grid.SetColumn(Library, narrow ? 4 : 0);
        Grid.SetRow(Library, narrow ? 1 : 0);
        Grid.SetRowSpan(Library, narrow ? 1 : 2);
        ShowPanels();
    }

    private void ShowPanels()
    {
        bool browsing = LibraryTab.IsVisible && LibraryTab.IsChecked == true;
        Library.IsVisible = !LibraryTab.IsVisible || browsing;
        Inspector.IsVisible = !browsing;
    }

    private void CancelInput(object? sender, EventArgs e)
    {
        _cancelNumberDrag?.Invoke();
        _playbackKeyDown = _restartKeyDown = false;
        Preview.CancelDrag();
    }

    private void SetNodes(bool important)
    {
        Preview.ShowNodes = Nodes.IsChecked == true;
        Preview.ImportantNodesOnly = important;
        NodesLabel.Text = important ? "Show Debug · Key Nodes" : "Show Debug";
        Preview.RedrawScene();
    }

    private bool SceneTarget => Preview.SelectedArea != null || _inspectingSlope || Preview.HasSelection &&
        (_sceneFocused || Vm.Selected.Parent == Vm.Document.Root);

    private void FindInLibrary()
    {
        if (LibraryTab.IsVisible) LibraryTab.IsChecked = true;
        Search.Focus();
        Search.SelectAll();
    }

    private void DuplicateSelected()
    {
        if (!Vm.Ready) return;
        if (SceneTarget) Preview.DuplicatePlatform();
        else Vm.Duplicate();
    }

    private void CommitField()
    {
        if (Fields.IsKeyboardFocusWithin || RangeStart.IsFocused || RangeEnd.IsFocused || ReactionCount.IsFocused) Preview.Focus();
    }

    private async System.Threading.Tasks.Task TestAsync()
    {
        if (!Vm.Ready) return;
        CommitField();
        Preview.Deselect();
        var followScale = Vm.Playing ? Preview.FollowScale : null;
        await Vm.PlayAsync();
        if (Vm.Playing && followScale != null) Preview.FrameRunner(followScale);
        Preview.Focus();
    }

    private void Toggle()
    {
        if (!Vm.Ready) return;
        Preview.Focus();
        Vm.TogglePreview();
    }

    private void StepFrame()
    {
        if (Vm.Playing) { Vm.Paused = true; Vm.Advance(true); }
        else Vm.Scrub(Vm.Frame + 1);
    }

    private void KeyPressed(object? sender, KeyEventArgs e)
    {
        if (!Vm.Ready || e.Source is not Control source) return;
        if (_cancelNumberDrag != null)
        {
            if (e.Key == Key.Escape) _cancelNumberDrag();
            e.Handled = true;
            return;
        }
        if (SourcePanel.IsVisible && e.Key == Key.Escape)
        {
            NavigateBack();
            e.Handled = true;
            return;
        }
        if (SourcePanel.IsKeyboardFocusWithin && e.Key is Key.Space or Key.Up or Key.Down or Key.Left or Key.Right or Key.Home or Key.End) return;
        bool typing = source is TextBox || source.FindAncestorOfType<TextBox>() != null;
        if (Preview.IsDragging)
        {
            if (e.Key == Key.Escape) Preview.CancelDrag();
            else if (e.Key is Key.LeftShift or Key.RightShift) Preview.MoveHandle(true);
            e.Handled = true;
            return;
        }
        bool scene = Preview.IsKeyboardFocusWithin && !Vm.Playing;
        if (e.Key == Key.S && e.KeyModifiers is (KeyModifiers.Control | KeyModifiers.Shift) or (KeyModifiers.Meta | KeyModifiers.Shift))
        {
            Vm.SaveAsCommand.Execute(null);
            e.Handled = true;
            return;
        }
        if (e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
        {
            if (e.Key == Key.S) { CommitField(); Vm.SaveCommand.Execute(null); }
            else if (e.Key == Key.F) FindInLibrary();
            else if (e.Key == Key.N) Vm.NewMovesCommand.Execute(null);
            else if (e.Key == Key.O) Vm.OpenMovesCommand.Execute(null);
            else if (typing) return;
            else if (scene && e.Key == Key.A) Preview.SelectAllPlatforms();
            else if (scene && e.Key == Key.C) { Preview.CopyPlatforms(); Redraw(); }
            else if (scene && e.Key == Key.V) Preview.PastePlatforms();
            else if (scene && e.Key == Key.X) { Preview.CopyPlatforms(); Preview.RemovePlatform(); }
            else if (e.Key == Key.Z) Vm.UndoCommand.Execute(null);
            else if (e.Key == Key.Y) Vm.RedoCommand.Execute(null);
            else if (e.Key == Key.D && Copy.IsEnabled) DuplicateSelected();
            else return;
        }
        else if (scene && Preview.HasSelection && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift
            && e.Key is Key.Up or Key.Down or Key.Left or Key.Right)
        {
            int step = e.KeyModifiers == KeyModifiers.Shift ? 10 : 1;
            Preview.MoveSelection(e.Key == Key.Left ? -step : e.Key == Key.Right ? step : 0,
                e.Key == Key.Up ? -step : e.Key == Key.Down ? step : 0);
        }
        else if (typing || e.KeyModifiers != KeyModifiers.None || source is ComboBox) return;
        else if (e.Key == Key.Space) _playbackKeyDown = true;
        else if (e.Key == Key.N)
        {
            if (Preview.ShowNodes && !Preview.ImportantNodesOnly) SetNodes(true);
            else Nodes.IsChecked = !Preview.ShowNodes;
        }
        else if (e.Key == Key.R && Vm.Playing)
        {
            if (!_restartKeyDown)
            {
                _restartKeyDown = true;
                _ = TestAsync();
            }
        }
        else if (e.Key == Key.F5) _ = TestAsync();
        else if (e.Key == Key.F) Preview.FrameRunner();
        else if (e.Key == Key.A) Preview.FitView();
        else if (e.Key == Key.Escape) { Vm.Stop(); Preview.Deselect(); }
        else if (e.Key == Key.Delete && Entries.IsKeyboardFocusWithin)
        {
            if (Entries.SelectedIndex >= 0) _ = DeleteEntry(_entries[Entries.SelectedIndex]);
        }
        else if (e.Key == Key.Delete && Remove.IsEnabled) _ = DeleteSelected();
        else if (e.Key == Key.Back && Back.IsEnabled) NavigateBack();
        else if (source is Slider or ComboBox) return;
        else if (Vm.Playing && e.Key is Key.Up or Key.Down or Key.Left or Key.Right)
            Vm.Press(Enum.Parse<KeyboardKey>(e.Key.ToString()));
        else if (e.Key == Key.Left) Vm.Scrub(Vm.Frame - 1);
        else if (e.Key == Key.Right) Vm.Scrub(Vm.Frame + 1);
        else if (e.Key == Key.Home) Vm.Scrub(Vm.PreviewFirst);
        else if (e.Key == Key.End) Vm.Scrub(Vm.PlaybackEnd);
        else return;
        e.Handled = true;
    }

    private void ChangeTool()
    {
        if (!_active) return;
        Preview.Deselect();
        Preview.Tool = Detectors.IsChecked == true ? PreviewTool.Detectors : Pose.IsChecked == true ? PreviewTool.Pose : PreviewTool.Motion;
        Vm.Stop();
        Redraw();
    }

    private void Redraw()
    {
        if (!_active || Vm.Document == null) return;
        bool run = Vm.Previewing || Vm.Playing && !Vm.Paused;
        if (run || !Vm.Playing && Vm.ShowPrediction && Vm.Prediction != null) _timer.Start();
        else _timer.Stop();
        Start.IsVisible = !run;
        Pause.IsVisible = run;
        Heading.Text = Vm.Playing ? Vm.Game.StateText : Vm.Scrubber is { SupportsRunner: false }
            ? "No runner preview for this animation" : Vm.PreviewHeading;
        PlayLabel.Text = Vm.Playing ? "Restart" : "Play with Controls";
        Play.IsEnabled = Vm.HasPose;
        AddArea.IsEnabled = !Vm.Playing;
        CutScene.IsEnabled = CopyScene.IsEnabled = Preview.HasSelection && !Vm.Playing;
        PasteScene.IsEnabled = Preview.CanPaste && !Vm.Playing;
        AllScene.IsEnabled = Vm.Platforms.Count > 0 && !Vm.Playing;
        Copy.IsEnabled = Remove.IsEnabled = Preview.HasSelection || Vm.Selected?.Parent != Vm.Document.Root;
        AddPlatform.IsEnabled = AddTrapezoid.IsEnabled = !Vm.Playing;
        Start.IsEnabled = Vm.Scrubber != null;
        AddInterval.IsEnabled = Vm.Move != null;
        if (!RangeStart.IsFocused) RangeStart.Text = Vm.First.ToString();
        if (!RangeEnd.IsFocused) RangeEnd.Text = Vm.Last.ToString();
        RangeStart.IsEnabled = RangeEnd.IsEnabled = Vm.Scrubber != null && !Vm.Playing;
        ReactionCount.IsEnabled = !Vm.Playing;
        if (_timelineFrameCount != Vm.TimelineLast || _shownPrediction != Vm.Prediction)
        {
            _timelineFrameCount = Vm.TimelineLast;
            _shownPrediction = Vm.Prediction;
            Timeline.UpdateTracks();
        }
        _bounds?.InvalidateVisual();
        Timeline.Follow();
        Preview.RedrawScene();
    }

    private object? _shownPrediction;
    private int _timelineFrameCount = -1;

    private void Switch(string section, RadioButton button)
    {
        if (!_active || _refreshing || button.IsChecked != true || !Vm.Ready) return;
        _history.Clear();
        var parent = Vm.Document.Root.Element(section)!;
        Vm.Select(parent.Elements().FirstOrDefault() ?? parent);
    }

    private static string EntryName(XElement node) => (string?)node.Attribute("Name") ?? node.Name.LocalName;

    private void EntryPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!Vm.Ready || _section != "Moves" || e.Source is not Visual source) return;
        var row = source as ListBoxItem ?? source.FindAncestorOfType<ListBoxItem>();
        if (row == null) return;
        int index = Entries.IndexFromContainer(row);
        if (index < 0 || index >= _entries.Length) return;
        var buttons = e.GetCurrentPoint(Entries).Properties;
        if (!buttons.IsLeftButtonPressed && !buttons.IsRightButtonPressed) return;
        var move = _entries[index];
        if (Entries.SelectedIndex == index && Vm.Selected != move)
        {
            _history.Clear();
            Vm.Select(move);
        }
        if (!buttons.IsRightButtonPressed) return;
        e.Handled = true;
        Entries.SelectedIndex = index;
        row.Focus();
        var menu = new ContextMenu();
        var rename = new MenuItem { Header = "Rename" };
        rename.Click += async (_, _) => await RenameMove(move);
        var delete = new MenuItem { Header = "Delete", InputGesture = new KeyGesture(Key.Delete) };
        delete.Click += async (_, _) => await DeleteEntry(move);
        var up = new MenuItem { Header = "Move Up", IsEnabled = move.ElementsBeforeSelf().Any() };
        up.Click += (_, _) => Vm.Reorder(false);
        var down = new MenuItem { Header = "Move Down", IsEnabled = move.ElementsAfterSelf().Any() };
        down.Click += (_, _) => Vm.Reorder(true);
        menu.Items.Add(rename);
        menu.Items.Add(delete);
        menu.Items.Add(new Separator());
        menu.Items.Add(up);
        menu.Items.Add(down);
        menu.Open(Entries);
    }

    private async System.Threading.Tasks.Task RenameMove(XElement move)
    {
        string? name = await AppServices.Dialogs.PromptAsync("Rename Move", "Name", EntryName(move), text =>
        {
            text = text.Trim();
            if (text.Length == 0) return "Enter a move name.";
            try { System.Xml.XmlConvert.VerifyNCName(text); }
            catch (System.Xml.XmlException) { return "Enter a valid XML element name."; }
            return Vm.Document.Moves.Elements().Any(m => m != move && m.Name.LocalName == text) ? "Already in use." : null;
        });
        if (name != null && move == Vm.Selected) Vm.Rename(name);
    }

    private void FillEntries()
    {
        bool wasRefreshing = _refreshing;
        _refreshing = true;
        string query = Search.Text?.Trim() ?? "";
        var parent = Vm.Document.Root.Element(_section);
        _entries = parent?.Elements().Where(n => EntryName(n).Contains(query, StringComparison.OrdinalIgnoreCase)
            || ((string?)n.Attribute("FileName"))?.Contains(query, StringComparison.OrdinalIgnoreCase) == true).ToArray() ?? [];
        EntryCount.Text = _entries.Length.ToString();
        EmptyLibrary.IsVisible = _entries.Length == 0;
        EmptyLibrary.Text = query.Length > 0 ? "No matches. Try another search." : "Select New to create the first entry.";
        // Replacing the list on every click takes focus away from the selected row.
        if (Entries.ItemsSource is not string[] names || !names.SequenceEqual(_entries.Select(EntryName)))
            Entries.ItemsSource = _entries.Select(EntryName).ToArray();
        Entries.SelectedIndex = Array.IndexOf(_entries, Vm.Entry);
        if (Entries.SelectedIndex >= 0) Entries.ScrollIntoView(Entries.SelectedIndex);
        _refreshing = wasRefreshing;
    }

    private void Refresh()
    {
        _refreshing = true;
        try
        {
            var node = Vm.Selected;
            bool keepPlatform = IsReaction(node) || IsEvent(node) || node.Name == "ReactionGroup" ||
                node.Parent != null && IsReaction(node.Parent);
            if (_shownDocument != Vm.Document || _shown != node && (Preview.SelectedArea != null || !keepPlatform))
                Preview.Deselect();
            else Preview.PruneSelection();
            _shownDocument = Vm.Document;
            _shownArea = Preview.SelectedArea;
            _shownSlope = Preview.SelectedTrapezoid;
            _inspectingSlope = _shownSlope != null && !keepPlatform;
            if (_shown != node) _sceneFocused = false;
            CloseSources();
            var entry = Vm.Entry;
            string section = (entry.Parent == Vm.Document.Root ? entry : entry.Parent!).Name.LocalName;
            if (_section != section) Search.Text = "";
            _section = section;
            var tab = section switch { "EventGroups" => EventsTab, "ReactionGroups" => ReactionsTab, _ => MovesTab };
            tab.IsChecked = true;
            LibraryTitle.Text = section switch { "EventGroups" => "Event Groups", "ReactionGroups" => "Reaction Groups", _ => "Moves" };
            Search.PlaceholderText = "Search " + LibraryTitle.Text.ToLowerInvariant();
            FillEntries();
            if (Entries.SelectedIndex < 0 && !string.IsNullOrEmpty(Search.Text)) { Search.Text = ""; FillEntries(); }
            if (_shown != node || _shownArea != null)
            {
                Details.Offset = default;
                _expandBounds = false;
            }
            _shown = node;
            if (_history.TryPeek(out var last) && last.Document != node.Document) _history.Clear();
            Back.IsEnabled = _history.Count > 0 || node != entry;
            ToMove.IsVisible = Vm.Move != null && node != Vm.Move;
            Copy.IsEnabled = Remove.IsEnabled = node.Parent != Vm.Document.Root || Preview.HasSelection;
            Up.IsEnabled = node.Parent != Vm.Document.Root && node.ElementsBeforeSelf().Any();
            Down.IsEnabled = node.Parent != Vm.Document.Root && node.ElementsAfterSelf().Any();
            Title.Text = Caption(node);
            ToolTip.SetTip(Title, Title.Text);
            UpdateTitleIcon(node);
            Fields.Children.Clear();
            if (_shownArea != null) InspectArea(_shownArea);
            else if (_inspectingSlope) InspectSlope(_shownSlope!);
            else if (node.Parent != Vm.Document.Root) BuildInspector(node);
            else Fields.Children.Add(new TextBlock { Text = "Select New in the library to create the first entry." });
            Timeline.UpdateTracks();
        }
        finally { _refreshing = false; }
    }

    private void Open(XElement node)
    {
        if (node == Vm.Selected) return;
        _history.Push(Vm.Selected);
        Vm.Select(node);
    }

    private void NavigateBack()
    {
        if (SourcePanel.IsVisible)
        {
            if (SourceSearch.IsVisible) Refresh();
            else ShowPreviousMoves();
            return;
        }
        if (Preview.SelectedArea != null || _inspectingSlope) { Preview.Deselect(); return; }
        if (_history.TryPop(out var prior) && prior.Document == Vm.Document.Root.Document)
            Vm.Select(prior);
        else if (Vm.Selected != Vm.Entry && Vm.Selected.Parent is { } parent)
            Vm.Select(parent.Name == "Reactions" ? parent.Parent! : parent);
    }

    private async System.Threading.Tasks.Task CreateEntry()
    {
        var parent = Vm.Document.Root.Element(_section)!;
        string kind = _section switch { "EventGroups" => "EventGroup", "ReactionGroups" => "ReactionGroup", _ => "Move" };
        string? name = await AppServices.Dialogs.PromptAsync("New " + Friendly(kind), "Name", "", text =>
        {
            if (string.IsNullOrWhiteSpace(text) || text.Contains('|')) return "Choose a name without |.";
            return parent.Elements().Any(n => EntryName(n) == text.Trim()) ? "Already in use." : null;
        });
        if (name == null) return;
        InspectorTab.IsChecked = true;
        _history.Clear();
        if (kind == "Move") Vm.Add(parent, name.Trim());
        else
        {
            var group = new XElement(kind, new XAttribute("Name", name.Trim()));
            Vm.Edit(() => parent.Add(group), group);
        }
    }

    private void RemoveChild(XElement node)
    {
        if (!Vm.Ready || node.Parent == null || node.Document != Vm.Document.Root.Document) return;
        var parent = node.Parent.Name == "Reactions" ? node.Parent.Parent! : node.Parent;
        if (node == Vm.Selected) _history.Clear();
        Vm.Edit(node.Remove, parent);
    }

    private async System.Threading.Tasks.Task DeleteSelected()
    {
        if (!Vm.Ready || !Remove.IsEnabled) return;
        if (SceneTarget) { Preview.RemovePlatform(); return; }
        if (Vm.Selected.Parent == Vm.Document.Root) return;
        var node = Vm.Selected;
        if (node != Vm.Entry)
        {
            RemoveChild(node);
            return;
        }
        await DeleteEntry(node);
    }

    private async System.Threading.Tasks.Task DeleteEntry(XElement node)
    {
        if (!Vm.Ready || node.Parent?.Parent != Vm.Document.Root) return;
        string kind = node.Parent == Vm.Document.Moves ? "move" : "group";
        if (!await AppServices.Dialogs.ConfirmAsync("Delete " + EntryName(node),
            $"Delete this {kind}? References to it will remain in place.", "Delete")) return;
        if (node.Parent?.Parent != Vm.Document.Root) return;
        var next = node.ElementsAfterSelf().FirstOrDefault() ?? node.ElementsBeforeSelf().LastOrDefault() ?? node.Parent!;
        _history.Clear();
        Vm.Edit(node.Remove, next);
    }
}
