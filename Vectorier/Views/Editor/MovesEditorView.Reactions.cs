using System;
using System.Linq;
using System.Xml.Linq;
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
        var labels = choices.Select((s, i) => $"{i + 1}. {SourceLabel(s)}").ToArray();
        var more = Picker("Choose another source", labels, label => Inspect(choices[Array.IndexOf(labels, label)]));
        more.Content = Glyph("ChevronDown", 11);
        more.Width = 34;
        Grid.SetColumn(more, 1);
        row.Children.Add(Tip(more, "Select another move and interval to preview this reaction."));
    }

    private void RefreshSources()
    {
        var options = Vm.Move == null ? Array.Empty<ReactionSource>() : Vm.SourcesFor(Vm.Move);
        PreviewSource.IsVisible = options.Length != 0;
        if (options.Length == 0)
        {
            PreviewSource.Child = null;
            return;
        }

        string alone = $"{Vm.Move!.Name} · No previous move";
        var labels = options.Select((s, i) => $"{i + 1}. {SourceLabel(s)}").Prepend(alone).ToArray();
        var title = Vm.Source == null ? alone : SourceLabel(Vm.Source);
        PreviewSource.Child = Picker(title, labels, label =>
        {
            int index = Array.IndexOf(labels, label);
            Vm.ChangeSource(index == 0 ? null : options[index - 1]);
            RefreshSources();
        }, description: label => label == alone ? "Start without a previous move." :
            "Play through this event first. If the reaction doesn't fire, the preview marks it as forced.", pinned: [alone]);
    }
}
