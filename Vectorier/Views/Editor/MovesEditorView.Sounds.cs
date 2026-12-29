using System;
using System.Linq;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using static Vectorier.Services.MoveVisualizer.MovesDocument;

namespace Vectorier.Views.Editor;

public partial class MovesEditorView
{
    private void SoundFields(XElement node)
    {
        var sounds = node.Elements("Sound").ToArray();
        bool frame = node.Name == "OnFrame";
        if (!frame && sounds.Length == 0) return;

        var add = Picker("+  Add Sound", Vm.Sounds, name => Vm.Edit(() =>
            node.Add(new XElement("Sound", new XAttribute("Name", name), new XAttribute("Type", 1)))));
        add.IsEnabled = Vm.Sounds.Count > 0;
        Section("Sounds", frame ? Tip(add, "Play a sound at this frame.") : null);
        if (!frame) Fields.Children.Add(Note("Vector only plays sounds on frame events. These entries are kept for compatibility."));
        if (Vm.Sounds.Count == 0) Fields.Children.Add(Note("Add WAV, MP3 or OGG files to the project’s sounds folder and reopen the editor."));
        if (frame && sounds.Length > 1) Fields.Children.Add(Note("These sounds play together."));

        for (int i = 0; i < sounds.Length; ++i)
        {
            var sound = sounds[i];
            var names = SoundNames(sound);
            var options = Vm.Sounds.Except(names).ToArray();
            var heading = new DockPanel { Margin = new Thickness(0, 3, 0, 0) };
            var variation = Picker("+  Variation", options, name =>
                Vm.SetValues(sound, ("Name", string.Join("|", names.Append(name)))));
            variation.IsEnabled = options.Length > 0;
            DockPanel.SetDock(variation, Dock.Right);
            heading.Children.Add(Tip(variation, "Pick one variation at random each time this sound plays."));
            string title = sounds.Length == 1 ? "Sound" : $"Sound {i + 1}";
            heading.Children.Add(new TextBlock { Text = names.Length > 1 ? title + " · Random" : title,
                TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
            Fields.Children.Add(heading);
            for (int j = 0; j < Math.Max(1, names.Length); ++j)
            {
                int index = j;
                string name = names.ElementAtOrDefault(index) ?? "";
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 4 };
                var replace = Picker(name.Length == 0 ? "Choose Sound" : name, options, value =>
                {
                    if (names.Length == 0) Vm.SetValues(sound, ("Name", value));
                    else
                    {
                        names[index] = value;
                        Vm.SetValues(sound, ("Name", string.Join("|", names)));
                    }
                });
                replace.IsEnabled = options.Length > 0;
                row.Children.Add(replace);
                var play = ActionButton("Preview " + name, () => _ = Vm.PreviewSoundAsync(name));
                play.Content = Glyph("Play", 13);
                play.Classes.Add("tool");
                play.IsEnabled = Vm.CanPreviewSound(name);
                Grid.SetColumn(play, 1);
                row.Children.Add(play);
                var remove = ActionButton("×", () =>
                {
                    if (names.Length <= 1) Vm.Edit(sound.Remove);
                    else Vm.SetValues(sound, ("Name", string.Join("|", names.Where((_, k) => k != index))));
                });
                remove.Classes.Add("tool");
                Grid.SetColumn(remove, 2);
                row.Children.Add(Tip(remove, "Remove " + (name.Length == 0 ? "sound" : name)));
                Fields.Children.Add(row);
                if (!play.IsEnabled)
                    Fields.Children.Add(Note(Vm.Sounds.Contains(name) ? "Only WAV files can be previewed here." : "Missing from the project’s sounds folder."));
            }
        }
    }
}
