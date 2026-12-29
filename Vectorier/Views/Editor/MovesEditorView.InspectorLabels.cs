using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Avalonia.Controls;
using static Vectorier.Services.MoveVisualizer.MovesDocument;

namespace Vectorier.Views.Editor;

public partial class MovesEditorView
{
    // AnimationInfo keeps both values as integers. Preserve unknown values from mods.
    private static readonly string[] MoveTypes = ["Normal Move", "Physics Move", "Trick", "Gadget", "Catch"];
    private static readonly string[] MoveSubtypes = ["None", "Jump", "Slide"];
    private static readonly string[] TypeTips =
    [
        "The usual choice for a move.",
        "Carry speed between consecutive physics moves when Use Speed & Gravity is on.",
        "Treat the move as a trick when a reaction starts it.",
        "Used by DoubleJump in the template. It has no special movement rule.",
        "Start an arrest when a hunter catches the runner."
    ];

    private static readonly string[] SubtypeTips =
    [
        "Do not count this as a jump or slide.",
        "Count the move as a jump in the game statistics.",
        "Count the move as a slide in the game statistics."
    ];

    private static string Friendly(string name) => name switch
    {
        "OnEnd" => "End of Interval", "OnFrame" => "At Frame", "Keys" => "Arrow Key", "OnCollision" => "Collision",
        "DetectorH" => "Horizontal Detector", "DetectorV" => "Vertical Detector", "OnTrigger" => "Trigger", "OnArea" => "Area",
        "VelosityX" or "VelocityX" => "Horizontal Speed", "VelosityY" or "VelocityY" => "Vertical Speed",
        "DeltaX" => "Horizontal Distance", "DeltaY" => "Vertical Distance",
        "Up" => "↑  Up", "Down" => "↓  Down", "Right" => "→  Right", "Left" => "←  Left",
        "Binding" => "Use Speed & Gravity", "MidFrames" => "In-Between Frames", "FirstFrame" or "Start" => "Start Frame",
        "End" or "EndFrame" => "End Frame", "PivotNode" => "Pivot Node", "SubType" => "Subtype",
        "FileName" => "Animation", "Min" => "Minimum", "Max" => "Maximum", "Types" => "Collides With",
        "SafeH" => "Safe Horizontal", "SafeV" => "Safe Vertical", "Action" => "Actions", "NodesWI" => "Snap Nodes",
        "AutoPositionDetectorH" => "Auto Position X", "AutoPositionDetectorV" => "Auto Position Y",
        "LandingPositionDetectorH" => "Landing Offset X", "LandingPositionDetectorV" => "Landing Offset Y",
        "PlatformAnticipationFrames" => "Look Ahead",
        "ConditionlessPlatformBoundH" => "Follow Platform on Horizontal Contact", "ConditionlessPlatformBoundV" => "Follow Platform on Vertical Contact",
        "ConditionlessPlatformBoundC" => "Follow Platform on Collision",
        "NoPlatformBoundX" => "Ignore Motion X", "NoPlatformBoundY" => "Ignore Motion Y",
        "CornerClingV" => "Vertical Corner", "CornerClingH" => "Horizontal Corner",
        "InsideH" => "Inside Horizontal", "InsideV" => "Inside Vertical",
        "SlopeH" => "Horizontal Slope", "SlopeV" => "Vertical Slope",
        "DeltaDetectorH" => "Horizontal Detector", "DeltaDetectorV" => "Vertical Detector",
        _ => Regex.Replace(name, "([a-z])([A-Z])", "$1 $2")
    };

    private static string Caption(XElement node)
    {
        if (IsReaction(node)) return "Reaction → " + node.Name.LocalName;
        if (node.Name == "Interval") return $"Interval {Number(node, "Start")}–{Number(node, "End")}";
        if (node.Name == "Keys") return Friendly((string?)node.Attribute("Key") ?? "Keys");
        if (node.Name == "OnFrame") return "Frame " + Number(node, "Frame");
        if (node.Name.LocalName is "DetectorH" or "DetectorV")
            return Friendly(node.Name.LocalName) + (Number(node, "Type") switch { 1 => " · Contact", 2 => " · Release", _ => "" });
        if (node.Name == "OnCollision" && node.Attribute("Types") != null)
            return "Collision · " + string.Join(", ", (node.Attribute("Types")?.Value.Split('|') ?? [])
                .Select(t => t switch { "1" => "Platform", "2" => "Primitive", "3" => "Animated", _ => t }));
        if (IsEvent(node) || node.Parent != null && IsReaction(node.Parent)) return Friendly(node.Name.LocalName);
        return EntryName(node);
    }

    private static string Help(XElement node, string name) => name switch
    {
        "Name" when node.Name.LocalName is "EventGroup" or "ReactionGroup" => "Rename this group and update its links.",
        "Name" => "Rename the move and update its reactions.",
        "FileName" => "Choose the animation the runner will use.",
        "ID" => "Type the numeric ID for this move.",
        "Type" when IsEvent(node) => "Choose whether touching or leaving a surface starts the event.",
        "Type" when IsReaction(node.Parent!) => "Choose which detector or collision to check.",
        "Type" => "Choose how the game treats this move.",
        "SubType" => "Choose whether this move counts as a jump or a slide.",
        "Priority" when IsReaction(node) => "When several reactions match, the highest priority wins.",
        "Priority" => "The priority number stored with this move.",
        "PivotNode" => "The point the game uses to line up the runner when the move starts.",
        "Loop" => "Save the Loop flag on this move. The timeline has a separate loop button.",
        "Mirror" => "Allow the move to mirror when the runner faces the other way.",
        "Binding" => "Use speed and gravity to move the runner. Turn off to follow the animation itself.",
        "FirstFrame" when IsReaction(node) => "Start the next move at this frame.",
        "FirstFrame" => "First frame to play. You can also drag the left end of the green bar.",
        "EndFrame" => "Last frame to play. Zero uses the end of the animation.",
        "Start" => "First frame where the events in this interval are active.",
        "End" => "Last frame where the events in this interval are active.",
        "MidFrames" => "Extra steps between frames. The default is 2. The game plays 0 at the same speed as 1.",
        "Target" => "Choose the move that starts when this reaction wins.",
        "Reverse" => "Turn the runner around when the next move starts.",
        "Key" => "Press this arrow key during gameplay to trigger the event.",
        "Frame" => "When to fire this event. Drag the diamond on the timeline to move it.",
        "Types" => "Choose which objects can trigger this collision.",
        "Corner" => "Choose which corner of the obstacle to measure from.",
        "Min" => "The smallest value that passes this condition. Remove for no lower limit.",
        "Max" => "The largest value that passes this condition. Remove for no upper limit.",
        "Safe" => "Protect the runner from platform collisions during this interval.",
        "SafeH" => "Protect the runner at the horizontal detector.",
        "SafeV" => "Protect the runner at the vertical detector.",
        "Lock" => "Prevent the hunter from starting a catch during this interval.",
        "Action" => "Allow tutorial prompts during this interval. Remove the setting to turn them off.",
        "Sides" => "Choose which sides of the obstacle can trigger this reaction.",
        "VelocityX" => "Horizontal speed. Drag the blue handle in the preview to change it.",
        "VelocityY" => "Vertical speed. Negative values move the runner up.",
        "Gravity" => "How much downward speed is added each frame. Drag the purple handle to adjust.",
        "DeltaDetectorH" => "How far the horizontal detector extends on each side.",
        "DeltaDetectorV" => "How far the vertical detector extends above and below.",
        "TriggerName" => "Name of the level trigger this reaction looks for.",
        "AutoPositionDetectorH" => "Use a positive value to move the horizontal detector ahead of the leading foot.",
        "AutoPositionDetectorV" => "Move the vertical detector ahead of the runner by this distance.",
        "LandingPositionDetectorH" => "Horizontal offset to use on landing.",
        "LandingPositionDetectorV" => "Vertical offset to use on landing.",
        "ConditionlessPlatformBoundH" => "Follow a platform when the horizontal detector touches it, even if no reaction matches.",
        "ConditionlessPlatformBoundV" => "Follow a platform when the vertical detector touches it, even if no reaction matches.",
        "ConditionlessPlatformBoundC" => "Follow a platform on collision, even if no reaction matches.",
        "NoPlatformBoundX" => "Ignore the platform’s horizontal motion during this interval.",
        "NoPlatformBoundY" => "Ignore the platform’s vertical motion during this interval.",
        "NodesWI" => "Move these nodes straight to the next pose.",
        "SlopeH" or "SlopeV" => "Choose the platform slopes where this reaction can start.",
        "InsideH" => "Choose whether the horizontal detector must touch a platform.",
        "InsideV" => "Choose whether the vertical detector must touch a platform.",
        "AreaName" => "Name of the level area that starts this reaction.",
        "CornerClingH" => "Choose which corner the horizontal detector can hold.",
        "CornerClingV" => "Choose which corner the vertical detector can hold.",
        "Part" => "Load this move as part of another animation.",
        "ItemName" => "Name of the item linked to this move.",
        "OnEndTrigger" => "Check for the end of the linked trigger.",
        "CornerCling" => "Allow the runner to cling to a corner.",
        "PlatformAnticipationFrames" => "How many frames ahead to look for a platform.",
        _ => $"Set {Friendly(name)} on {Caption(node)}."
    };

    private static T Tip<T>(T control, string text) where T : Control
    {
        ToolTip.SetTip(control, text);
        return control;
    }

    private static ComboBox Choice(string value, string[] labels, int first, Action<string> set, string[]? tips = null)
    {
        int index = int.TryParse(value, out int number) ? number - first : -1;
        var box = new ComboBox { HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
        for (int i = 0; i < labels.Length; ++i)
            box.Items.Add(Tip(new ComboBoxItem { Content = labels[i] }, tips?[i] ?? labels[i]));
        if (index < 0 || index >= labels.Length)
        {
            index = labels.Length;
            box.Items.Add(new ComboBoxItem { Content = $"Custom ({value})" });
        }
        box.SelectedIndex = index;
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedIndex >= 0 && box.SelectedIndex < labels.Length && box.SelectedIndex != index)
                set((box.SelectedIndex + first).ToString(System.Globalization.CultureInfo.InvariantCulture));
        };
        return box;
    }
}
