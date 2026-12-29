using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using static Vectorier.Services.MoveVisualizer.MovesDocument;

namespace Vectorier.Views.Editor;

public partial class MovesEditorView
{
    private bool _expandBounds;
    private Controls.IntervalBounds? _bounds;
    private static readonly string[] Keys = ["Left", "Up", "Down", "Right"];
    private static readonly string[] Flags = ["Binding", "Loop", "Mirror", "Reverse", "Safe", "SafeH", "SafeV",
        "Lock", "Part", "ConditionlessPlatformBound", "CornerCling", "OnEndTrigger", "ConditionlessPlatformBoundH", "ConditionlessPlatformBoundV", "ConditionlessPlatformBoundC"];

    private static TextBlock Note(string text) => new()
        { Text = text, Classes = { "dim" }, TextWrapping = TextWrapping.Wrap, FontSize = 11 };

    private static Button ActionButton(string label, Action action)
    {
        var button = new Button { Content = label, HorizontalContentAlignment = HorizontalAlignment.Center };
        button.Click += (_, _) => action();
        return Tip(button, label);
    }

    private static Grid Row(XElement node, string name, Control control)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("114,*"), Classes = { "field" }, ColumnSpacing = 4 };
        var label = new TextBlock { Text = Friendly(name), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        Tip(label, Help(node, name));
        Tip(control, Help(node, name));
        grid.Children.Add(label);
        Grid.SetColumn(control, 1);
        control.HorizontalAlignment = HorizontalAlignment.Stretch;
        grid.Children.Add(control);
        return grid;
    }

    private void Section(string name, Button? add = null)
    {
        var header = new DockPanel { Margin = new Thickness(0, 6, 0, 1) };
        if (add != null)
        {
            DockPanel.SetDock(add, Dock.Right);
            header.Children.Add(add);
        }
        header.Children.Add(new TextBlock { Classes = { "section" }, Text = name, VerticalAlignment = VerticalAlignment.Center });
        Fields.Children.Add(header);
    }

    private void Link(string text, XElement target, string? detail = null)
    {
        var button = ActionButton("", () => Open(target));
        button.Classes.Add("tool");
        button.HorizontalAlignment = button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        var panel = new DockPanel();
        var arrow = new TextBlock { Text = "›", FontSize = 16, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(arrow, Dock.Right);
        panel.Children.Add(arrow);
        var lines = new StackPanel { Spacing = 2 };
        lines.Children.Add(new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis });
        if (!string.IsNullOrEmpty(detail)) lines.Children.Add(Note(detail));
        panel.Children.Add(lines);
        button.Content = panel;
        Fields.Children.Add(Tip(button, "Open " + text));
    }

    private static Button Picker(string title, IEnumerable<string> values, Action<string> choose,
        bool friendly = false, Func<string, string>? description = null)
    {
        var button = new Button { Content = title + "   ▾", HorizontalAlignment = HorizontalAlignment.Stretch };
        button.Click += (_, _) =>
        {
            var flyout = new Flyout();
            var panel = new StackPanel { Width = 235, Spacing = 4 };
            var search = Tip(new Controls.SearchBox { PlaceholderText = "Filter…" }, "Type part of the name to find it.");
            var list = new ListBox { MaxHeight = 260 };
            var options = values.Distinct().ToArray();
            void Filter()
            {
                list.ItemsSource = options.Where(s => (friendly ? Friendly(s) : s)
                    .Contains(search.Text ?? "", StringComparison.OrdinalIgnoreCase))
                    .Select(s => Tip(new ListBoxItem { Content = friendly ? Friendly(s) : s, Tag = s },
                        description?.Invoke(s) ?? (friendly ? Friendly(s) : s))).ToArray();
            }
            Filter();
            list.SelectionChanged += (_, _) =>
            {
                if (list.SelectedItem is not ListBoxItem { Tag: string value }) return;
                flyout.Hide();
                choose(value);
            };
            if (options.Length > 8)
            {
                panel.Children.Add(search);
                search.TextChanged += (_, _) => Filter();
                flyout.Opened += (_, _) => search.Focus();
            }
            panel.Children.Add(list);
            flyout.Content = panel;
            flyout.ShowAt(button);
        };
        return Tip(button, title);
    }

    private void BuildInspector(XElement node)
    {
        bool move = node.Parent == Vm.Document.Moves;
        bool group = node.Name.LocalName is "EventGroup" or "ReactionGroup";
        bool interval = node.Name == "Interval";
        bool reaction = IsReaction(node);
        bool evt = IsEvent(node);
        _bounds = null;
        var used = new HashSet<string>();
        void Field(string name)
        {
            used.Add(name);
            Fields.Children.Add(Row(node, name, EditorFor(node, name)));
        }

        void Checks(params string[] names)
        {
            var row = new WrapPanel();
            foreach (string name in names)
            {
                used.Add(name);
                var check = (CheckBox)EditorFor(node, name);
                check.Content = Friendly(name);
                check.Margin = new Thickness(0, 0, 14, 0);
                row.Children.Add(Tip(check, Help(node, name)));
            }
            Fields.Children.Add(row);
        }

        if (node != Vm.Entry)
        {
            var path = new WrapPanel();
            foreach (var parent in node.Ancestors().Reverse().SkipWhile(x => x != Vm.Entry).Where(x => x.Name != "Reactions"))
            {
                var link = ActionButton(Caption(parent), () => Open(parent));
                link.Classes.Add("tool");
                path.Children.Add(Tip(link, "Return to " + Caption(parent)));
                path.Children.Add(new TextBlock { Text = " › ", VerticalAlignment = VerticalAlignment.Center });
            }
            path.Children.Add(new TextBlock { Text = Caption(node), VerticalAlignment = VerticalAlignment.Center });
            Fields.Children.Add(path);
            if (Vm.Entry.Name.LocalName is "EventGroup" or "ReactionGroup")
                Fields.Children.Add(Note($"Shared group · Changes apply to all {References(Vm.Entry).Length} links."));
        }
        if (move)
        {
            Fields.Children.Add(Row(node, "Name", TextField(node.Name.LocalName, Vm.Rename)));
            Field("FileName");
            Field("ID");
            Field("Type");
            Field("SubType");
            Field("Priority");
            Field("PivotNode");
            Checks("Loop", "Mirror");
            Field("FirstFrame");
            Field("EndFrame");
            Field("MidFrames");
            Checks("Binding");
        }
        if (group)
        {
            Field("Name");
            var links = References(node);
            Fields.Children.Add(Note($"Shared group · {links.Length} links. Changes apply to every use."));
            if (links.Length > 0)
            {
                var targets = links.Select((x, i) => (Name: $"{i + 1}. {EntryName(x.AncestorsAndSelf().First(n => n.Parent?.Parent == Vm.Document.Root))} · {Caption(x)}", Node: x)).ToArray();
                Fields.Children.Add(Picker("Used By", targets.Select(x => x.Name), name => Open(targets.First(x => x.Name == name).Node)));
            }
        }
        if (interval)
        {
            Field("Start");
            Field("End");
            Checks("Safe", "Lock");
            used.UnionWith(["LT", "RB"]);
        }
        if (evt)
        {
            if (node.Name == "Keys") Field("Key");
            if (node.Name == "OnFrame") Field("Frame");
            if (node.Name.LocalName is "DetectorH" or "DetectorV") Field("Type");
            if (node.Name == "OnCollision") Field("Types");
        }
        if (reaction)
        {
            var target = Vm.Document.Moves.Element(node.Name);
            Fields.Children.Add(Row(node, "Target", Picker(node.Name.LocalName, Vm.Document.Moves.Elements().Select(EntryName).Append("Death"), Vm.Rename)));
            if (target != null) Link("Open " + target.Name.LocalName, target);
            Field("FirstFrame");
            Field("Priority");
            Field("Reverse");
        }
        if (IsReaction(node.Parent!))
        {
            Field("Type");
            Field("Corner");
            Field("Min");
            Field("Max");
        }

        if (interval || evt && node.Name.LocalName is "Keys" or "DetectorH" or "DetectorV" or "OnEnd")
            used.Add("Groups");
        foreach (var attribute in node.Attributes().Where(a => !used.Contains(a.Name.LocalName)))
        {
            string key = attribute.Name.LocalName;
            var editor = EditorFor(node, key);
            Grid field;
            if (editor is CheckBox check)
            {
                check.Content = Friendly(key);
                field = new Grid { ColumnDefinitions = new ColumnDefinitions("*") };
                field.Children.Add(Tip(check, Help(node, key)));
            }
            else field = Row(node, key, editor);
            var remove = Tip(ActionButton("×", () => Vm.Edit(attribute.Remove)), "Remove " + Friendly(key));
            remove.Classes.Add("tool");
            field.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            Grid.SetColumn(remove, field.ColumnDefinitions.Count - 1);
            field.Children.Add(remove);
            Fields.Children.Add(field);
        }
        var candidates = Vm.Document.Fields(node).Concat(OptionalFields(node))
            .Except(used).Where(key => node.Attribute(key) == null).OrderBy(Friendly).ToArray();
        if (candidates.Length > 0)
            Fields.Children.Add(Tip(Picker("+  Add Property", candidates,
                key => Vm.SetValues(node, (key, DefaultValue(key))), true, key => Help(node, key)), "Choose a setting to add."));

        if (used.Contains("Groups"))
            GroupLinks(node, interval ? "EventGroups" : "ReactionGroups");

        if (move || interval || group || reaction || evt)
        {
            bool events = interval || node.Name == "EventGroup";
            string kind = move ? "Interval" : events ? "Event" : reaction ? "Condition" : "Reaction";
            var add = move ? ActionButton("+  Add Interval", () => Vm.Add(node, "Interval"))
                : Picker("+  Add " + kind, Vm.Document.Children(node), name => Vm.Add(node, name), events || reaction);
            Section((node.Attribute("Groups") != null ? "Local " : "") + kind + "s", Tip(add, kind switch
            {
                "Interval" => "Start an interval at the playhead. Drag its ends on the timeline.",
                "Event" => "Choose what can trigger a reaction.",
                "Reaction" => "Choose the move to play when this event happens.",
                _ => "Choose a condition the runner must meet for this reaction."
            }));
            var children = evt ? node.Element("Reactions")?.Elements() ?? [] : node.Elements();
            foreach (var child in children.Where(c => c.Name != "Sound" && c.Name != "Reactions"))
            {
                string? detail = null;
                if (IsEvent(child))
                {
                    var targets = child.Element("Reactions")?.Elements().Select(n => n.Name.LocalName) ?? [];
                    detail = string.Join(", ", targets.Take(4));
                    if (child.Attribute("Groups") is { } groups) detail += "   ↗ " + groups.Value;
                }
                else if (child.Name == "Interval")
                    detail = (string?)child.Attribute("Groups") ?? string.Join(", ", child.Elements().Select(Caption).Distinct().Take(3));
                else if (IsReaction(child)) detail = $"Frame {Number(child, "FirstFrame")}   ·   Priority {Number(child, "Priority")}";
                Link(Caption(child), child, detail);
            }
        }

        if (interval)
        {
            var custom = node.Attribute("LT") != null && node.Attribute("RB") != null;
            var bounds = new StackPanel { Spacing = 4 };
            if (custom)
            {
                bounds.Children.Add(Note("Drag the corners to resize the collision box."));
                _bounds = new Controls.IntervalBounds(Vm, node) { Height = 164, ClipToBounds = true };
                bounds.Children.Add(_bounds);
                bounds.Children.Add(ActionButton("Use Model Bounds", () => Vm.SetValues(node, ("LT", null), ("RB", null))));
            }
            else bounds.Children.Add(ActionButton("Customize Bounds", () => { _expandBounds = true; Vm.SetValues(node, ("LT", "-100|-150"), ("RB", "100|150")); }));
            var expander = new Expander { Classes = { "component" }, Header = "Collision Bounds", Content = bounds,
                IsExpanded = custom && _expandBounds };
            expander.Expanding += (_, _) => _expandBounds = true;
            expander.Collapsing += (_, _) => _expandBounds = false;
            Fields.Children.Add(Tip(expander, "Choose the collision box for this interval."));
        }
    }

    private IEnumerable<string> OptionalFields(XElement node)
    {
        if (node.Parent == Vm.Document.Moves)
            return ["VelocityX", "VelocityY", "Gravity", "DeltaDetectorH", "DeltaDetectorV", "AutoPositionDetectorH",
                "AutoPositionDetectorV", "LandingPositionDetectorH", "LandingPositionDetectorV", "PlatformAnticipationFrames"];
        if (node.Name == "Interval")
            return ["Action", "NoPlatformBoundX", "NoPlatformBoundY", "ConditionlessPlatformBoundH",
                "ConditionlessPlatformBoundV", "ConditionlessPlatformBoundC"];
        if (IsReaction(node))
            return ["CornerCling", "CornerClingH", "CornerClingV", "SafeH", "SafeV", "Mirror", "OnEndTrigger",
                "PivotNode", "TriggerName", "AreaName", "Sides", "SlopeH", "SlopeV", "NodesWI", "InsideH", "InsideV"];
        return [];
    }

    private static string DefaultValue(string key) => key switch
    {
        "PivotNode" or "NodesWI" => "DetectorH",
        "TriggerName" or "AreaName" or "ItemName" => "",
        "Action" => "1",
        _ => Flags.Contains(key) ? "1" : "0"
    };

    private XElement[] References(XElement group) => Vm.Document.Root.Descendants()
        .Where(x => (x.Name == "Interval") == (group.Name == "EventGroup")
            && ((string?)x.Attribute("Groups"))?.Split('|').Contains(EntryName(group)) == true).ToArray();

    private void GroupLinks(XElement node, string section)
    {
        var groups = Vm.Document.Root.Element(section)!.Elements().ToArray();
        var names = ((string?)node.Attribute("Groups"))?.Split('|', StringSplitOptions.RemoveEmptyEntries) ?? [];
        Section(section == "EventGroups" ? "Linked Event Groups" : "Linked Reaction Groups");
        foreach (string name in names)
        {
            var group = groups.FirstOrDefault(x => EntryName(x) == name);
            var row = new DockPanel();
            var unlink = ActionButton("Unlink", () =>
            {
                var rest = names.Where(s => s != name).ToArray();
                Vm.SetValues(node, ("Groups", rest.Length == 0 ? null : string.Join("|", rest)));
            });
            Tip(unlink, "Remove this link and keep the shared group.");
            unlink.Classes.Add("tool");
            DockPanel.SetDock(unlink, Dock.Right);
            row.Children.Add(unlink);
            var link = ActionButton(group == null ? "Missing · " + name : "Open  →  " + name, () => Open(group!));
            Tip(link, "Edit the shared group. Changes affect all its links.");
            link.IsEnabled = group != null;
            link.HorizontalAlignment = HorizontalAlignment.Stretch;
            row.Children.Add(link);
            Fields.Children.Add(row);
            if (group != null)
            {
                var keys = group.Elements("Keys").ToArray();
                if (keys.Length == 0)
                    Fields.Children.Add(Note(string.Join(", ", group.Elements().Select(Caption).Distinct().Take(4))));
                foreach (var key in keys)
                {
                    string targets = string.Join(", ", key.Element("Reactions")?.Elements().Select(x => x.Name.LocalName).Take(2) ?? []);
                    Link(Caption(key) + "   →   " + (targets.Length == 0 ? (string?)key.Attribute("Groups") : targets), key);
                }
            }
        }
        var available = groups.Select(EntryName).Except(names).ToArray();
        if (available.Length > 0) Fields.Children.Add(Picker("+  Link Group", available,
            name => Vm.SetValues(node, ("Groups", string.Join("|", names.Append(name))))));
    }

    private TextBox TextField(string value, Action<string> commit)
    {
        var box = new TextBox { Text = value };
        box.LostFocus += (_, _) =>
        {
            if (!_refreshing && box.Text != value) commit(box.Text ?? "");
        };
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) box.Text = value;
            if (e.Key is Key.Enter or Key.Escape) Preview.Focus();
        };
        return box;
    }

    private TextBox SliderField(XElement node, string name, string value, Action<string> set)
    {
        var box = TextField(value, text =>
        {
            bool whole = name is "Frame" or "FirstFrame" or "ItemID" or "PressType" or "Trick" or "Type" or "SubType";
            if (whole)
            {
                if (int.TryParse(text, out int number) && number >= 0)
                {
                    set(number.ToString(CultureInfo.InvariantCulture));
                    return;
                }
            }
            else if ((double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
                || double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out n)) && float.IsFinite((float)n))
            {
                // The slider is a convenient drag range. Typed values can go past either end.
                set(n.ToString(CultureInfo.InvariantCulture));
                return;
            }
            Vm.Select(node);
            Vm.Status = $"Enter {(whole ? "a non-negative whole number" : "a number")} for {Friendly(name)}.";
        });
        box.Width = 58;
        box.MinWidth = 0;
        box.Padding = new Thickness(3, 1);
        box.Margin = new Thickness(4, 0, 0, 0);
        box.VerticalAlignment = VerticalAlignment.Center;
        box.TextAlignment = TextAlignment.Right;
        return Tip(box, "Type an exact value. Enter applies it and Esc cancels.");
    }

    private Control EditorFor(XElement node, string name)
    {
        var attribute = node.Attribute(name);
        string value = attribute?.Value ?? "";
        void Set(string text)
        {
            if (attribute != null) Vm.SetField(attribute, text);
            else Vm.SetValues(node, (name, text));
        }
        bool move = node.Parent == Vm.Document.Moves;
        if (move && name == "Type")
            return Choice(attribute?.Value ?? "1", MoveTypes, 1, Set, TypeTips);
        if (move && name == "SubType")
            return Choice(attribute?.Value ?? "0", MoveSubtypes, 0, text =>
            {
                if (text == "0") Vm.SetValues(node, (name, null));
                else Set(text);
            }, SubtypeTips);
        if (attribute == null)
            value = name switch
            {
                "MidFrames" => "2",
                "Priority" when move => "1",
                "Priority" or "ID" or "FirstFrame" or "EndFrame" or "Frame" => "0",
                _ => value
            };
        if (name is "Priority" or "ID" or "Start" or "End" || move && name is ("FirstFrame" or "EndFrame"))
            return TextField(value, text =>
            {
                if (int.TryParse(text, out int number) && (number >= 0 || name is "ID" or "Priority"))
                    Set(number.ToString(CultureInfo.InvariantCulture));
                else
                {
                    Vm.Select(node);
                    Vm.Status = "Enter a whole number for " + Friendly(name) + ".";
                }
            });
        if (Flags.Contains(name))
        {
            var check = new CheckBox { IsChecked = value == "1" || attribute == null && name == "Mirror" && node.Parent == Vm.Document.Moves };
            check.Click += (_, _) => Set(check.IsChecked == true ? "1" : "0");
            return check;
        }
        if (name == "Key")
        {
            var keys = new WrapPanel();
            foreach (string key in Keys)
            {
                var button = new ToggleButton { Content = Friendly(key).Substring(0, 1), IsChecked = key == value, Classes = { "tool" } };
                ToolTip.SetTip(button, key);
                button.Click += (_, _) => Set(key);
                keys.Children.Add(button);
            }
            return keys;
        }
        if (name == "Type" && node.Name.LocalName is "DetectorH" or "DetectorV")
            return Choice(attribute?.Value ?? "0", ["None", "Contact", "Release"], 0, Set);
        if (name is "InsideH" or "InsideV")
            return Choice(value, ["No Contact", "Contact"], 0, Set);
        if (name == "NodesWI" && Vm.Model != null)
        {
            var nodes = value.Split('|', StringSplitOptions.RemoveEmptyEntries);
            var stack = new StackPanel { Spacing = 3 };
            foreach (string item in nodes)
            {
                var row = new DockPanel();
                var remove = ActionButton("×", () =>
                {
                    var rest = nodes.Where(n => n != item).ToArray();
                    Vm.SetValues(node, (name, rest.Length == 0 ? null : string.Join("|", rest)));
                });
                remove.Classes.Add("tool");
                DockPanel.SetDock(remove, Dock.Right);
                row.Children.Add(Tip(remove, "Remove " + item));
                row.Children.Add(new TextBlock { Text = item, VerticalAlignment = VerticalAlignment.Center });
                stack.Children.Add(row);
            }
            stack.Children.Add(Picker("+  Add Node", Vm.Model.NodeNamesOrdered.Except(nodes),
                item => Set(string.Join("|", nodes.Append(item)))));
            return stack;
        }
        if (name is "Types" or "Sides" or "Action" or "SlopeH" or "SlopeV")
        {
            var choices = new WrapPanel();
            string[] options = name switch
            {
                "Types" => ["Platform", "Primitive", "Animated"],
                "Sides" => ["Top", "Right", "Bottom", "Left"],
                "SlopeH" or "SlopeV" => ["Flat", "Uphill", "Downhill"],
                _ => ["1", "2", "3", "4"]
            };
            int offset = name is "Sides" or "SlopeH" or "SlopeV" ? 0 : 1;
            var current = value.Split('|', StringSplitOptions.RemoveEmptyEntries).ToList();
            if (name == "Types")
            {
                var any = new ToggleButton { Content = "Any", IsChecked = current.Count == 0, Classes = { "tool" } };
                any.Click += (_, _) => Vm.SetValues(node, (name, null));
                choices.Children.Add(Tip(any, "Allow collisions with all object types."));
            }
            for (int i = 0; i < options.Length; i++)
            {
                string id = (i + offset).ToString();
                var toggle = new ToggleButton { Content = options[i], IsChecked = current.Contains(id), Classes = { "tool" } };
                if (name == "Types") toggle.Padding = new Thickness(2, 4);
                toggle.Click += (_, _) =>
                {
                    if (!current.Remove(id)) current.Add(id);
                    Vm.SetValues(node, (name, current.Count == 0 ? null : string.Join("|", current)));
                };
                choices.Children.Add(Tip(toggle, "Toggle " + options[i]));
            }
            return choices;
        }
        if (name == "FileName") return Picker(value, Vm.Files, Set);
        if (name == "PivotNode") return Picker(value, Vm.Model?.NodeNamesOrdered ?? [], Set);
        if (name == "Type" && IsReaction(node.Parent!))
        {
            string[] values = ["H", "V", "C"];
            string[] labels = ["Horizontal Detector", "Vertical Detector", "Collision"];
            int index = Array.IndexOf(values, value);
            return Picker(index < 0 ? value : labels[index], labels, text => Set(values[Array.IndexOf(labels, text)]));
        }
        if (name is "Corner" or "CornerClingH" or "CornerClingV")
        {
            string[] corners = ["Any", "↖  Top Left", "↗  Top Right", "↘  Bottom Right", "↙  Bottom Left"];
            return Picker(corners[Math.Clamp(Number(node, name, -1) + 1, 0, 4)], corners,
                text => Set((Array.IndexOf(corners, text) - 1).ToString()));
        }
        if (name is "Name" or "TriggerName" or "ItemName" or "AreaName")
            return TextField(value, Set);
        if (name is "Min" or "Max" && attribute == null)
            return ActionButton("+  Set Limit", () => Set("0"));
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) || !double.IsFinite(n))
            return TextField(value, Set);
        double limit = Math.Max(name switch
        {
            "Gravity" => 20,
            "VelocityX" or "VelocityY" => 100,
            _ => 400
        }, Math.Abs(n));
        double min = name is "DeltaDetectorH" or "DeltaDetectorV" or "MidFrames" or "Frame" or "FirstFrame" or "Type" or "Corner" or "Sides" ? 0 : -limit;
        if (name == "Frame") min = Number(node.Parent!, "Start");
        double max = name switch
        {
            "MidFrames" => 3,
            "Frame" => Math.Max(n, Number(node.Parent!, "End", Vm.LastFrame)),
            "FirstFrame" => Math.Max(n, Number(Vm.Document.Moves.Element(node.Name) ?? node, "EndFrame") is > 0 and var end ? end : 120),
            "Type" or "SubType" or "Sides" => Math.Max(n, 10),
            _ => limit
        };
        var panel = new DockPanel { ClipToBounds = true };
        Control readout = name == "MidFrames"
            ? new TextBlock { Text = value, MinWidth = 30, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center }
            : SliderField(node, name, value, Set);
        if (name is "Min" or "Max" && attribute != null)
        {
            var remove = ActionButton("×", () => Vm.Edit(attribute.Remove));
            remove.Classes.Add("tool");
            Tip(remove, "Remove this limit.");
            DockPanel.SetDock(remove, Dock.Right);
            panel.Children.Add(remove);
        }
        DockPanel.SetDock(readout, Dock.Right);
        panel.Children.Add(readout);
        // Keep the full slider template but trim the empty space around its thumb.
        var slider = new Slider { Margin = new Thickness(0, name == "MidFrames" ? -7 : -12),
            Minimum = name == "MidFrames" ? 0 : Math.Min(min, n), Maximum = Math.Max(max, 1), Value = n,
            IsSnapToTickEnabled = true, TickFrequency = name == "Gravity" || value.Contains('.') ? .1 : 1, SmallChange = 1 };
        if (name == "MidFrames")
        {
            slider.TickPlacement = TickPlacement.BottomRight;
            slider.LargeChange = 1;
        }
        string SliderValue() => slider.Value.ToString("0.##", CultureInfo.InvariantCulture);
        slider.ValueChanged += (_, _) =>
        {
            if (readout is TextBox box) box.Text = SliderValue();
            else if (readout is TextBlock label) label.Text = SliderValue();
        };
        void Commit()
        {
            if (!_refreshing && slider.Value != n) Set(SliderValue());
        }
        slider.AddHandler(PointerReleasedEvent, (_, _) => Commit(), Avalonia.Interactivity.RoutingStrategies.Bubble, true);
        slider.KeyUp += (_, _) => Commit();
        panel.Children.Add(Tip(slider, Help(node, name)));
        return panel;
    }
}
