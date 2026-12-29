using System;
using System.Linq;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Vectorier.Services.MoveVisualizer;

namespace Vectorier.Views.Editor;

public partial class MovesEditorView
{
    private static string SourceLabel(ReactionSource source)
    {
        string range = source.Start == source.End ? $"{source.Start}" : $"{source.Start}–{source.End}";
        string first = source.First < 0 ? "start" : $"frame {source.First}";
        return $"{source.Move.Name} · {Caption(source.Event)} · {range} → {source.Reaction.Name} at {first}";
    }

    private void ReactionPreview(XElement reaction, XElement target)
    {
        var choices = Vm.SourcesFor(target).Where(s => s.Reaction == reaction)
            .OrderByDescending(s => s.Move == Vm.Move && s.Start <= Vm.Frame && Vm.Frame <= s.End)
            .ThenByDescending(s => s.Move == Vm.Move).ToArray();
        if (choices.Length == 0)
        {
            Link($"Open {target.Name}", target, "No move uses this reaction yet.");
            return;
        }

        void Inspect(ReactionSource source)
        {
            _history.Push(Vm.Selected);
            Vm.Select(target, source);
        }

        var preferred = choices[0];
        var button = ActionButton($"Preview from {preferred.Move.Name}", () => Inspect(preferred), "RunFast");
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        var row = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 1 };
        row.Children.Add(Tip(button, $"Replay {SourceLabel(preferred)}. The timeline starts at the reaction. If the event doesn't fire, the preview marks the transition as forced."));
        Fields.Children.Add(row);
        if (choices.Length <= 1) return;
        var more = ActionButton("Choose another move", () => OpenSources(target, choices, Inspect));
        more.Content = Glyph("ChevronRight", 11);
        more.Width = 34;
        Grid.SetColumn(more, 1);
        row.Children.Add(Tip(more, "Choose another move to preview this reaction."));
    }

    private ReactionSource[] _sourceChoices = [];
    private Action<ReactionSource>? _selectSource;
    private string _sourceTarget = "";

    private void PreviewFrom(XElement move)
    {
        var choices = Vm.SourcesFor(move);
        if (choices.Length == 0) return;

        void Choose(ReactionSource? source)
        {
            Vm.Stop();
            Vm.ChangeSource(source);
            Refresh();
        }

        var row = new DockPanel();
        if (Vm.Source != null)
        {
            var clear = ActionButton("×", () => Choose(null));
            clear.Classes.Add("tool");
            DockPanel.SetDock(clear, Dock.Right);
            row.Children.Add(Tip(clear, "Preview this move alone."));
        }
        var button = ActionButton(Vm.Source?.Move.Name.LocalName ?? "This move only",
            () => OpenSources(move, choices, Choose), "RunFast");
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        var content = (DockPanel)button.Content!;
        var arrow = Glyph("ChevronRight", 11);
        DockPanel.SetDock(arrow, Dock.Right);
        content.Children.Insert(0, arrow);
        row.Children.Add(Tip(button, Vm.Source == null ? "Choose a previous move." : SourceLabel(Vm.Source)));
        Fields.Children.Add(Row(move, "Preview from", row));
    }

    private void OpenSources(XElement target, ReactionSource[] choices, Action<ReactionSource> select)
    {
        Vm.Stop();
        _sourceChoices = choices;
        _sourceTarget = target.Name.LocalName;
        _selectSource = select;
        SourceSearch.Text = "";
        Details.IsVisible = ToMove.IsVisible = TitleIcon.IsVisible = false;
        Back.IsEnabled = SourcePanel.IsVisible = true;
        ShowPreviousMoves();
    }

    private void CloseSources()
    {
        if (!SourcePanel.IsVisible) return;
        SourcePanel.IsVisible = false;
        Details.IsVisible = true;
        SourceRows.Children.Clear();
        _selectSource = null;
        _sourceChoices = [];
    }

    private void ShowPreviousMoves()
    {
        Title.Text = $"Preview {_sourceTarget} from";
        ToolTip.SetTip(Title, Title.Text);
        SourceSearch.IsVisible = true;
        SourceSearch.Focus();
        SourceRows.Children.Clear();
        SourceScroll.Offset = default;
        string query = SourceSearch.Text?.Trim() ?? "";
        var groups = _sourceChoices.GroupBy(s => s.Move)
            .Where(g => g.Key.Name.LocalName.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(g => g.Key.Name.LocalName.Equals(query, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(g => g.Key == Vm.Source?.Move)
            .ThenBy(g => g.Key.Name.LocalName, StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups)
        {
            var moves = group.ToArray();
            bool multiple = moves.Length > 1;
            string name = group.Key.Name.LocalName;
            var button = ActionButton(name, () =>
            {
                if (multiple) ShowTransitions(moves);
                else _selectSource?.Invoke(moves[0]);
            }, "RunFast");
            button.Classes.Add("tool");
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.Padding = new Thickness(8, 7);
            if (multiple)
            {
                var next = Glyph("ChevronRight", 11);
                DockPanel.SetDock(next, Dock.Right);
                ((DockPanel)button.Content!).Children.Insert(0, next);
            }
            SourceRows.Children.Add(Tip(button, multiple ? $"Choose between {moves.Length} transitions from {name}." : SourceLabel(moves[0])));
        }
        if (SourceRows.Children.Count == 0) SourceRows.Children.Add(Note("No matching moves"));
    }

    private void ShowTransitions(ReactionSource[] choices)
    {
        Title.Text = $"{choices[0].Move.Name} → {_sourceTarget}";
        ToolTip.SetTip(Title, Title.Text);
        SourceSearch.IsVisible = false;
        SourceRows.Children.Clear();
        SourceScroll.Offset = default;
        foreach (var source in choices.OrderBy(s => s.Start).ThenBy(s => s.End))
        {
            string range = source.Start == source.End ? $"Frame {source.Start}" : $"Frames {source.Start}–{source.End}";
            string first = source.First < 0 ? "Start" : $"Frame {source.First}";
            var button = ActionButton(Caption(source.Event), () => _selectSource?.Invoke(source), Direction(source.Event));
            button.Classes.Add("tool");
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.Padding = new Thickness(8, 8);
            var panel = new StackPanel { Spacing = 4 };
            var heading = (Control)button.Content!;
            button.Content = null;
            panel.Children.Add(heading);
            var timing = new Grid { ColumnDefinitions = new("*,Auto,*"), ColumnSpacing = 8 };
            timing.Children.Add(Note(range));
            var arrow = Glyph("ArrowRight", 11);
            Grid.SetColumn(arrow, 1);
            timing.Children.Add(arrow);
            var entry = Note(first);
            Grid.SetColumn(entry, 2);
            timing.Children.Add(entry);
            panel.Children.Add(timing);
            button.Content = panel;
            SourceRows.Children.Add(Tip(button, SourceLabel(source)));
        }
        SourceRows.Children.OfType<Button>().FirstOrDefault()?.Focus();
    }
}
