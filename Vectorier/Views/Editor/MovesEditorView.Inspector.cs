using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Automation;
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
        "Lock", "Part", "NoPlatformBoundX", "NoPlatformBoundY", "ConditionlessPlatformBound",
        "CornerCling", "OnEndTrigger", "ConditionlessPlatformBoundH", "ConditionlessPlatformBoundV", "ConditionlessPlatformBoundC"];

    private static TextBlock Note(string text) => new()
        { Text = text, Classes = { "dim" }, TextWrapping = TextWrapping.Wrap, FontSize = 11 };

    private static readonly Geometry DetectorHIcon = Geometry.Parse("M0,0 H3 V5 H9 V0 H12 V14 H9 V8 H3 V14 H0 Z");
    private static readonly Geometry DetectorVIcon = Geometry.Parse("M0,0 H3 L6,10 L9,0 H12 L7.5,14 H4.5 Z");

    private static void SetGlyph(PathIcon icon, string name)
    {
        icon.Data = name switch
        {
            "DetectorH" => DetectorHIcon,
            "DetectorV" => DetectorVIcon,
            _ => Application.Current?.FindResource("Icon." + name) as Geometry
        };
    }

    private static PathIcon Glyph(string name, double size = 14)
    {
        var icon = new PathIcon { Width = size, Height = size };
        SetGlyph(icon, name);
        return icon;
    }

    private static string? EventIcon(string name) => name switch
    {
        "DetectorH" or "DetectorV" => name,
        "Keys" => "Key", "OnEnd" => "SkipEnd", "OnFrame" => "Timeline",
        "OnCollision" => "Object", "OnArea" => "Area",
        "Width" or "DeltaX" => "ArrowRight", "Height" or "DeltaY" => "ArrowDown",
        "VelosityX" or "VelosityY" => "RunFast",
        _ => null
    };

    private static string? Direction(XElement node)
    {
        if (IsReaction(node)) return "RunFast";
        if (node.Name == "Keys" && (string?)node.Attribute("Key") is { } key && Keys.Contains(key)) return "Arrow" + key;
        return IsEvent(node) || node.Parent != null && IsReaction(node.Parent) ? EventIcon(node.Name.LocalName) : null;
    }

    private void UpdateTitleIcon(XElement node)
    {
        var icon = Direction(node);
        TitleIcon.IsVisible = icon != null;
        TitleIcon.Width = TitleIcon.Height = 14;
        if (icon != null) SetGlyph(TitleIcon, icon);
    }

    private static Button CommandButton(string label, bool picker = false, string? icon = null)
    {
        var button = new Button { HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(7, 4) };
        if (label == "×")
        {
            button.Content = Glyph("Close", 11);
            AutomationProperties.SetName(button, "Remove");
            return button;
        }
        bool add = label.StartsWith("+  ", StringComparison.Ordinal);
        if (add)
        {
            label = label[3..];
            icon = "Plus";
            button.Classes.Add("tool");
        }
        var panel = new DockPanel();
        if (icon != null)
        {
            var glyph = Glyph(icon, add ? 11 : 14);
            glyph.Margin = new Thickness(0, 0, 6, 0);
            panel.Children.Add(glyph);
        }
        if (picker)
        {
            var more = Glyph("ChevronDown", 10);
            more.Margin = new Thickness(6, 0, 0, 0);
            DockPanel.SetDock(more, Dock.Right);
            panel.Children.Add(more);
        }
        panel.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap });
        button.Content = panel;
        AutomationProperties.SetName(button, label);
        return button;
    }

    private static Button ActionButton(string label, Action action, string? icon = null)
    {
        var button = CommandButton(label, icon: icon);
        button.Click += (_, _) => action();
        return Tip(button, label);
    }

    private Grid Row(XElement node, string name, Control control)
    {
        string columns = name switch { "Key" => "Auto,*", "Sides" => "72,*", _ => "112,*" };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(columns), Classes = { "field" }, ColumnSpacing = 4 };
        var label = new TextBlock { Text = Friendly(name), TextTrimming = TextTrimming.None,
            TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        Tip(label, Help(node, name));
        Tip(control, Help(node, name));
        if (name == "Key")
        {
            var divider = new Border { Child = label, BorderThickness = new Thickness(0, 0, 1, 0),
                Padding = new Thickness(0, 0, 10, 0), Margin = new Thickness(0, 4, 3, 4) };
            divider.Bind(Border.BorderBrushProperty, divider.GetResourceObservable("AppBorderStrong"));
            grid.Children.Add(divider);
        }
        else grid.Children.Add(label);
        Grid.SetColumn(control, 1);
        if (name != "Key") control.HorizontalAlignment = HorizontalAlignment.Stretch;
        grid.Children.Add(control);
        EnableNumberDrag(node, name, label, control);
        return grid;
    }

    private void Divider(double top = 6)
    {
        var line = new Border { Height = 1, Margin = new Thickness(0, top, 0, 1) };
        line.Bind(Border.BackgroundProperty, line.GetResourceObservable("AppBorderStrong"));
        Fields.Children.Add(line);
    }

    private void Section(string name, Button? add = null)
    {
        Divider();
        var header = new DockPanel { MinHeight = 26 };
        if (add != null)
        {
            DockPanel.SetDock(add, Dock.Right);
            header.Children.Add(add);
        }
        header.Children.Add(new TextBlock { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, Text = name, VerticalAlignment = VerticalAlignment.Center });
        Fields.Children.Add(header);
    }

    private void RemovableRow(Control content, XElement node)
    {
        var row = new DockPanel();
        var remove = ActionButton("×", () => RemoveChild(node));
        remove.Classes.Add("tool");
        string label = "Remove " + Caption(node);
        AutomationProperties.SetName(remove, label);
        DockPanel.SetDock(remove, Dock.Right);
        row.Children.Add(Tip(remove, label));
        row.Children.Add(content);
        Fields.Children.Add(row);
    }

    private void Link(string text, XElement target, string? detail = null, bool removable = false)
    {
        var button = new Button { Padding = new Thickness(5, 4) };
        button.Click += (_, _) => Open(target);
        AutomationProperties.SetName(button, "Open " + text);
        button.Classes.Add("tool");
        button.HorizontalAlignment = button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        var panel = new DockPanel();
        if (Direction(target) is { } icon)
        {
            var key = Glyph(icon, 16);
            key.Margin = new Thickness(0, 0, 9, 0);
            panel.Children.Add(key);
        }
        var arrow = Glyph("ChevronRight", 11);
        arrow.Margin = new Thickness(6, 0, 0, 0);
        DockPanel.SetDock(arrow, Dock.Right);
        panel.Children.Add(arrow);
        var lines = new StackPanel { Spacing = 2 };
        lines.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrEmpty(detail)) lines.Children.Add(Note(detail));
        panel.Children.Add(lines);
        button.Content = panel;
        Tip(button, "Open " + text);
        if (removable) RemovableRow(button, target);
        else Fields.Children.Add(button);
    }

    private static Button Picker(string title, IEnumerable<string> values, Action<string> choose,
        bool friendly = false, Func<string, string>? description = null, string[]? pinned = null)
    {
        var button = CommandButton(title, true);
        if (!title.StartsWith("+  ", StringComparison.Ordinal)) button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.Click += (_, _) =>
        {
            var flyout = new Flyout();
            var panel = new StackPanel { MinWidth = 235, MaxWidth = 440, Spacing = 4 };
            var search = Tip(new Controls.SearchBox { PlaceholderText = "Filter…" }, "Filter by name.");
            var list = new ListBox { MaxHeight = 260 };
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            var empty = Note("No matches");
            var options = values.Distinct().ToArray();
            var first = (pinned ?? []).Intersect(options).ToArray();
            if (first.Length > 0) options = first.Concat(options.Except(first)).ToArray();
            ListBoxItem Option(string key)
            {
                string label = friendly ? Friendly(key) : key;
                var line = new DockPanel();
                if (friendly && EventIcon(key) is { } icon)
                {
                    var glyph = Glyph(icon);
                    glyph.Margin = new Thickness(0, 0, 8, 0);
                    line.Children.Add(glyph);
                }
                line.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap });
                var item = new ListBoxItem { Content = line, Tag = key, HorizontalContentAlignment = HorizontalAlignment.Stretch };
                AutomationProperties.SetName(item, label);
                return Tip(item, description?.Invoke(key) ?? label);
            }
            void Filter()
            {
                var items = options.Where(s => (friendly ? Friendly(s) : s)
                    .Contains(search.Text ?? "", StringComparison.OrdinalIgnoreCase))
                    .Select(Option).ToArray();
                int split = items.TakeWhile(item => first.Contains(item.Tag as string)).Count();
                if (split > 0 && split < items.Length)
                {
                    var item = items[split];
                    item.BorderThickness = new Thickness(0, 1, 0, 0);
                    item.Bind(BorderBrushProperty, item.GetResourceObservable("AppBorderStrong"));
                }
                list.ItemsSource = items;
                empty.IsVisible = items.Length == 0;
                list.IsVisible = !empty.IsVisible;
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
            panel.Children.Add(empty);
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

        if (_shownSlope != null && (evt || node.Name == "ReactionGroup"))
            SlopeField(_shownSlope, "Trapezoid");

        if (node != Vm.Entry)
        {
            var path = new WrapPanel { LineSpacing = 2, Margin = new Thickness(0, 1, 0, 2) };
            foreach (var parent in node.AncestorsAndSelf().Reverse().SkipWhile(x => x != Vm.Entry).Where(x => x.Name != "Reactions"))
            {
                if (parent != Vm.Entry) path.Children.Add(Glyph("ChevronRight", 9));
                if (parent == node)
                {
                    var current = new DockPanel { Margin = new Thickness(7, 5), VerticalAlignment = VerticalAlignment.Center };
                    if (Direction(parent) is { } icon)
                    {
                        var glyph = Glyph(icon);
                        glyph.Margin = new Thickness(0, 0, 6, 0);
                        current.Children.Add(glyph);
                    }
                    current.Children.Add(new TextBlock { Text = Caption(node), TextWrapping = TextWrapping.Wrap });
                    path.Children.Add(current);
                    continue;
                }
                var link = ActionButton(Caption(parent), () => Open(parent), Direction(parent));
                link.Classes.Add("tool");
                path.Children.Add(Tip(link, "Return to " + Caption(parent)));
            }
            RemovableRow(path, node);
            Divider(0);
        }
        if (move)
        {
            Fields.Children.Add(Row(node, "Name", TextField(node.Name.LocalName, Vm.Rename)));
            Field("FileName");
            PreviewFrom(node);
            Field("ID");
            Field("Type");
            Field("SubType");
            Field("Priority");
            Field("PivotNode");
            Checks("Loop", "Mirror");
            Field("FirstFrame");
            Field("EndFrame");
            Field("MidFrames");
            Divider();
            Checks("Binding");
        }
        if (group)
        {
            Field("Name");
            var links = References(node);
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
            Checks("Safe", "Lock", "Action");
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
            var selector = Picker(node.Name.LocalName, Vm.Document.Moves.Elements().Select(EntryName).Append("Death"), Vm.Rename);
            Fields.Children.Add(Row(node, "Reaction", selector));
            if (target != null) ReactionPreview(node, target);
            Divider();
            Field("FirstFrame");
            Field("Priority");
            Checks("Reverse");
        }
        if (IsReaction(node.Parent!))
        {
            ConditionInspector(node, Field);
            return;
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
                check.Content = new TextBlock { Text = Friendly(key), TextWrapping = TextWrapping.Wrap };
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
                key => Vm.SetValues(node, (key, DefaultValue(key))), true, key => Help(node, key)), "Choose a Setting to Add."));

        if (evt || node.Elements("Sound").Any()) SoundFields(node);

        if (used.Contains("Groups"))
            GroupLinks(node, interval ? "EventGroups" : "ReactionGroups");

        if (move || interval || group || reaction || evt)
        {
            bool events = interval || node.Name == "EventGroup";
            string kind = move ? "Interval" : events ? "Event" : reaction ? "Condition" : "Reaction";
            var add = move ? ActionButton("+  Add Interval", () => Vm.Add(node, "Interval"))
                : Picker("+  Add " + kind, Vm.Document.Children(node), name => Vm.Add(node, name), events || reaction,
                    key => events || reaction ? Help(node, key) : "Start " + key + " for this reaction.");
            Section(kind + "s", Tip(add, kind switch
            {
                "Interval" => "Add a new Interval.",
                "Event" => "Add an Event for the Reactions to happen.",
                "Reaction" => "Choose a move for this event.",
                _ => "Set a requirement for this reaction."
            }));
            if (reaction) ConditionPrompt(add);
            var children = evt ? node.Element("Reactions")?.Elements() ?? [] : node.Elements();
            foreach (var child in children.Where(c => c.Name != "Sound" && c.Name != "Reactions"))
            {
                if (reaction)
                {
                    ConditionLink(child);
                    continue;
                }
                string? detail = null;
                if (IsEvent(child)) detail = EventSummary(child);
                else if (child.Name == "Interval")
                    detail = (string?)child.Attribute("Groups") ?? string.Join(", ", child.Elements().Where(IsEvent).Select(Caption).Distinct().Take(3));
                else if (IsReaction(child)) detail = $"Frame {Number(child, "FirstFrame")}   ·   Priority {Number(child, "Priority")}";
                Link(Caption(child), child, detail, removable: true);
            }
        }

        if (interval)
        {
            Divider();
            var custom = node.Attribute("LT") != null && node.Attribute("RB") != null;
            var bounds = new StackPanel { Spacing = 4 };
            if (custom)
            {
                _bounds = new Controls.IntervalBounds(Vm, node) { Height = 164, ClipToBounds = true };
                bounds.Children.Add(_bounds);
                bounds.Children.Add(Tip(ActionButton("Use Model Bounds", () => Vm.SetValues(node, ("LT", null), ("RB", null))),
                    "Restore the runner’s default collision box."));
            }
            else bounds.Children.Add(Tip(ActionButton("Customize Bounds", () => { _expandBounds = true; Vm.SetValues(node, ("LT", "-100|-150"), ("RB", "100|150")); }),
                "Set a Custom Collision Box for this Interval."));
            var expander = new Expander { Classes = { "component" }, Header = "Collision Bounds", Content = bounds,
                IsExpanded = custom && _expandBounds };
            expander.Expanding += (_, _) => _expandBounds = true;
            expander.Collapsing += (_, _) => _expandBounds = false;
            Fields.Children.Add(Tip(expander, "Choose the Collision Box for this Interval."));
        }
    }

    private IEnumerable<string> OptionalFields(XElement node)
    {
        if (node.Parent == Vm.Document.Moves)
            return ["ItemName", "VelocityX", "VelocityY", "Gravity", "DeltaDetectorH", "DeltaDetectorV", "AutoPositionDetectorH",
                "AutoPositionDetectorV", "LandingPositionDetectorH", "LandingPositionDetectorV", "PlatformAnticipationFrames"];
        if (node.Name == "Interval")
            return ["NoPlatformBoundX", "NoPlatformBoundY", "ConditionlessPlatformBoundH",
                "ConditionlessPlatformBoundV", "ConditionlessPlatformBoundC"];
        if (IsReaction(node))
            return ["CornerCling", "CornerClingH", "CornerClingV", "SafeH", "SafeV", "Mirror", "OnEndTrigger",
                "PivotNode", "AreaName", "Sides", "SlopeH", "SlopeV", "NodesWI", "InsideH", "InsideV"];
        return [];
    }

    private static string DefaultValue(string key) => key switch
    {
        "PivotNode" or "NodesWI" => "DetectorH",
        "AreaName" or "ItemName" => "",
        _ => Flags.Contains(key) ? "1" : "0"
    };

    private XElement[] References(XElement group) => Vm.Document.Root.Descendants()
        .Where(x => (x.Name == "Interval") == (group.Name == "EventGroup")
            && ((string?)x.Attribute("Groups"))?.Split('|').Contains(EntryName(group)) == true).ToArray();

    private static string EventSummary(XElement evt)
    {
        var targets = evt.Element("Reactions")?.Elements().Select(EntryName).ToArray() ?? [];
        string moves = string.Join(", ", targets.Take(3));
        if (targets.Length > 3) moves += $" +{targets.Length - 3}";
        string groups = ((string?)evt.Attribute("Groups") ?? "").Replace("|", ", ");
        string sounds = SoundSummary(evt);
        if (sounds.Length > 0) sounds = "Sound · " + sounds;
        return string.Join(" · ", new[] { moves, groups, sounds }.Where(x => x.Length > 0));
    }

    private void GroupLinks(XElement node, string section)
    {
        var groups = Vm.Document.Root.Element(section)!.Elements().ToArray();
        var names = ((string?)node.Attribute("Groups"))?.Split('|', StringSplitOptions.RemoveEmptyEntries) ?? [];
        var available = groups.Select(EntryName).Except(names).ToArray();
        if (names.Length == 0 && available.Length == 0) return;
        string kind = section == "EventGroups" ? "Event Group" : "Reaction Group";
        var add = available.Length == 0 ? null : Picker("+  " + kind, available,
            name => Vm.SetValues(node, ("Groups", string.Join("|", names.Append(name)))));
        Section(kind + "s", add);
        foreach (string name in names)
        {
            var group = groups.FirstOrDefault(x => EntryName(x) == name);
            var row = new DockPanel();
            var unlink = ActionButton("Remove", () =>
            {
                var rest = names.Where(s => s != name).ToArray();
                Vm.SetValues(node, ("Groups", rest.Length == 0 ? null : string.Join("|", rest)));
            });
            Tip(unlink, "Unlink this group here without deleting it.");
            unlink.Classes.Add("tool");
            DockPanel.SetDock(unlink, Dock.Right);
            row.Children.Add(unlink);
            var link = ActionButton(group == null ? "Missing · " + name : name, () => Open(group!), "Group");
            Tip(link, "Edit " + name + " wherever it’s used.");
            link.IsEnabled = group != null;
            link.Classes.Add("tool");
            link.HorizontalAlignment = HorizontalAlignment.Stretch;
            row.Children.Add(link);
            Fields.Children.Add(new Border { Classes = { "panel-header" }, Padding = new Thickness(2, 0), Child = row });
            if (group == null) continue;
            var events = group.Elements().Where(IsEvent).OrderByDescending(x => x.Name == "Keys").ToArray();
            foreach (var item in events.Take(4))
                Link(Caption(item), item, EventSummary(item));
            if (events.Length > 4) Link($"View all {events.Length} events", group);
        }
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
            bool whole = name is "Frame" or "FirstFrame" or "ItemID" or "Trick" or "Type" or "SubType";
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
        return Tip(box, "Press Enter to apply or Esc to cancel.");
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
                if (int.TryParse(text, out int number) && (number >= 0 || name == "Priority"))
                    Set(number.ToString(CultureInfo.InvariantCulture));
                else
                {
                    Vm.Select(node);
                    Vm.Status = name == "ID" ? "Enter a whole number of 0 or higher for ID."
                        : "Enter a whole number for " + Friendly(name) + ".";
                }
            });
        if (name == "Action")
        {
            // Even Action="0" counts. Only removing the attribute turns it off.
            var check = new CheckBox { IsChecked = attribute != null };
            check.Click += (_, _) => Vm.SetValues(node, (name, check.IsChecked == true ? "1" : null));
            return check;
        }
        if (Flags.Contains(name))
        {
            bool enabled = name is "NoPlatformBoundX" or "NoPlatformBoundY"
                ? float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float motion) && motion > 0
                : value == "1" || attribute == null && name == "Mirror" && node.Parent == Vm.Document.Moves;
            var check = new CheckBox { IsChecked = enabled };
            check.Click += (_, _) => Set(check.IsChecked == true ? "1" : "0");
            return check;
        }
        if (name == "Key")
        {
            var keys = new UniformGrid { Columns = 4, MaxWidth = 168, HorizontalAlignment = HorizontalAlignment.Left };
            foreach (string key in Keys)
            {
                var button = new ToggleButton
                {
                    Content = Glyph("Arrow" + key, 16), IsChecked = key == value, Classes = { "tool" },
                    Margin = new Thickness(1), MinHeight = 30, HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Center
                };
                button.Bind(BorderBrushProperty, button.GetResourceObservable("AppBorder"));
                AutomationProperties.SetName(button, key);
                ToolTip.SetTip(button, $"Play Reaction when pressing {key}.");
                button.Click += (_, _) => { button.IsChecked = true; if (key != value) Set(key); };
                keys.Children.Add(button);
            }
            if (Keys.Contains(value)) return keys;
            var legacy = new StackPanel { Spacing = 3 };
            legacy.Children.Add(keys);
            legacy.Children.Add(Note($"Key “{value}” has no arrow assigned."));
            return legacy;
        }
        if (name == "Type" && node.Name.LocalName is "DetectorH" or "DetectorV")
            return Choice(attribute?.Value ?? "0", ["None", "Collision", "No Collision"], 0, Set,
                [$"Play reactions when {node.Name} touches or leaves a platform.",
                 $"Play reactions when {node.Name} first touches a platform.",
                 $"Play reactions when {node.Name} leaves a platform."]);
        if (name is "InsideH" or "InsideV")
            return Choice(value, ["No Collision", "Collision"], 0, Set,
                [$"Require Detector{name[^1]} to not touch a Platform.",
                 $"Require Detector{name[^1]} to touch a Platform."]);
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
                row.Children.Add(new TextBlock { Text = item, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
                stack.Children.Add(row);
            }
            stack.Children.Add(Picker("+  Add Node", Vm.Model.NodeNamesOrdered.Except(nodes),
                item => Set(string.Join("|", nodes.Append(item)))));
            return stack;
        }
        if (name is "Types" or "Sides" or "SlopeH" or "SlopeV")
        {
            Panel choices = name switch
            {
                "Types" => new UniformGrid { Columns = 1 },
                "Sides" => new UniformGrid { Columns = 2 },
                _ => new WrapPanel { ItemSpacing = 3, LineSpacing = 3 }
            };
            string[] options = name switch
            {
                "Types" => CollisionTypes,
                "Sides" => ["Top", "Right", "Bottom", "Left"],
                _ => ["Flat", "Uphill", "Downhill"]
            };
            int offset = name == "Types" ? 1 : 0;
            var current = value.Split('|', StringSplitOptions.RemoveEmptyEntries).ToList();
            if (name == "Types")
            {
                var any = new ToggleButton { Content = "Any", IsChecked = current.Count == 0, Classes = { "tool" } };
                any.Bind(BorderBrushProperty, any.GetResourceObservable("AppBorder"));
                any.Click += (_, _) => Vm.SetValues(node, (name, null));
                choices.Children.Add(Tip(any, "Allow collisions with all object types."));
            }
            for (int i = 0; i < options.Length; i++)
            {
                string id = (i + offset).ToString();
                var label = new TextBlock { Text = options[i], TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
                var toggle = new ToggleButton { Content = label, IsChecked = current.Contains(id), Classes = { "tool" } };
                AutomationProperties.SetName(toggle, options[i]);
                toggle.Bind(BorderBrushProperty, toggle.GetResourceObservable("AppBorder"));
                toggle.Click += (_, _) =>
                {
                    if (!current.Remove(id)) current.Add(id);
                    Vm.SetValues(node, (name, current.Count == 0 ? null : string.Join("|", current)));
                };
                choices.Children.Add(Tip(toggle, name switch
                {
                    "Types" when i == 0 => "React when the runner’s body hits a platform.",
                    "Types" when i == 1 => "React when the runner hits a physics model.",
                    "Types" => "React when the runner hits an animated or static model.",
                    "Sides" => $"Allow collisions with the {options[i].ToLowerInvariant()} edge.",
                    _ => $"Allow {options[i].ToLowerInvariant()} platforms at Detector{name[^1]}."
                }));
            }
            if (choices is UniformGrid)
            {
                foreach (ToggleButton choice in choices.Children)
                {
                    choice.HorizontalAlignment = HorizontalAlignment.Stretch;
                    choice.HorizontalContentAlignment = HorizontalAlignment.Center;
                    choice.Margin = new Thickness(1);
                    choice.Padding = new Thickness(2);
                }
            }
            return choices;
        }
        if (name == "FileName") return Picker(value, Vm.Files, Set);
        if (name == "PivotNode")
            return Picker(value, Vm.Model?.NodeNamesOrdered ?? [], Set, pinned: ["DetectorH", "DetectorV", "COM"]);
        if (name == "Type" && IsReaction(node.Parent!))
        {
            string[] values = ["H", "V", "C"];
            string[] labels = ["DetectorH", "DetectorV", "Collision"];
            int index = Array.IndexOf(values, value);
            return Picker(index < 0 ? value : labels[index], labels, text => Set(values[Array.IndexOf(labels, text)]),
                description: source => source == "Collision" ? "Measure where the runner hits the platform."
                    : $"Measure where {source} touches the platform.");
        }
        if (name is "CornerClingH" or "CornerClingV")
        {
            string[] corners = ["Top Left", "Top Right", "Bottom Right", "Bottom Left"];
            int index = Number(node, name, -1);
            return Picker(index is >= 0 and <= 3 ? corners[index] : "Select Corner", corners,
                text => Set(Array.IndexOf(corners, text).ToString(CultureInfo.InvariantCulture)),
                description: corner => $"Snap Detector{name[^1]} to the {corner.ToLowerInvariant()} platform corner.");
        }
        if (name == "ItemName" && attribute != null)
        {
            var field = new DockPanel();
            var pick = new Button { Content = Glyph("Tricks"), Classes = { "tool" }, Margin = new Thickness(4, 0, 0, 0) };
            AutomationProperties.SetName(pick, "Select Trick");
            pick.Click += async (_, _) => await Vm.SelectTrickAsync(attribute);
            DockPanel.SetDock(pick, Dock.Right);
            field.Children.Add(Tip(pick, "Select Trick"));
            field.Children.Add(TextField(value, Set));
            return field;
        }
        if (name is "Name" or "ItemName" or "AreaName")
            return TextField(value, Set);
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
