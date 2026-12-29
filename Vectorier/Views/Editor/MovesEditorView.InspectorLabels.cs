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

    // PrimitiveAnimated covers both animated and static models.
    private static readonly string[] CollisionTypes = ["Platform", "Physics Model", "Animated / Static Model"];

    private static string Friendly(string name) => name switch
    {
        "OnEnd" => "On End", "OnFrame" => "At Frame", "Keys" => "Arrow Key", "OnCollision" => "Collision",
        "OnTrigger" => "Trigger", "OnArea" => "Area",
        "VelosityX" or "VelocityX" => "Horizontal Speed", "VelosityY" or "VelocityY" => "Vertical Speed",
        "DeltaX" => "Horizontal Distance", "DeltaY" => "Vertical Distance",
        "Binding" => "Use Speed & Gravity", "MidFrames" => "In-Between Frames", "FirstFrame" or "Start" => "Start Frame",
        "End" or "EndFrame" => "End Frame", "PivotNode" => "Pivot Node", "SubType" => "Subtype",
        "FileName" => "Animation", "Min" => "Minimum", "Max" => "Maximum", "Types" => "Collides With",
        "SafeH" => "SafeH", "SafeV" => "SafeV", "Action" => "Actions", "NodesWI" => "Snap Nodes",
        "AutoPositionDetectorH" => "DetectorH Auto Position", "AutoPositionDetectorV" => "DetectorV Auto Position",
        "LandingPositionDetectorH" => "DetectorH Landing Offset", "LandingPositionDetectorV" => "DetectorV Landing Offset",
        "PlatformAnticipationFrames" => "Look Ahead", "OnEndTrigger" => "On Area Exit",
        "CornerCling" => "Snap DetectorV to Top Left",
        "ConditionlessPlatformBoundH" => "Follow Platform on DetectorH Collision", "ConditionlessPlatformBoundV" => "Follow Platform on DetectorV Collision",
        "ConditionlessPlatformBoundC" => "Follow Platform on Collision",
        "NoPlatformBoundX" => "Ignore Platform Motion X", "NoPlatformBoundY" => "Ignore Platform Motion Y",
        "CornerClingV" => "DetectorV Corner", "CornerClingH" => "DetectorH Corner",
        "InsideH" => "DetectorH Contact", "InsideV" => "DetectorV Contact",
        "SlopeH" => "DetectorH Slope", "SlopeV" => "DetectorV Slope",
        "DetectorH" or "DeltaDetectorH" => "DetectorH", "DetectorV" or "DeltaDetectorV" => "DetectorV",
        _ => Regex.Replace(name, "([a-z])([A-Z])", "$1 $2")
    };

    private static string Caption(XElement node)
    {
        if (IsReaction(node)) return node.Name.LocalName;
        if (node.Name == "Interval") return $"Interval {Number(node, "Start")}–{Number(node, "End")}";
        if (node.Name == "Keys") return (string?)node.Attribute("Key") is { } key && Keys.Contains(key) ? key : "Unassigned Key";
        if (node.Name == "OnFrame") return "Frame " + Number(node, "Frame");
        if (node.Name.LocalName is "DetectorH" or "DetectorV")
            return Friendly(node.Name.LocalName) + (Number(node, "Type") switch { 1 => " · Collision", 2 => " · No Collision", _ => "" });
        if (node.Name == "OnCollision" && node.Attribute("Types") != null)
            return "Collision · " + string.Join(", ", (node.Attribute("Types")?.Value.Split('|') ?? [])
                .Select(t => int.TryParse(t, out int n) && n > 0 && n <= CollisionTypes.Length ? CollisionTypes[n - 1] : t));
        if (IsEvent(node) || node.Parent != null && IsReaction(node.Parent)) return Friendly(node.Name.LocalName);
        return EntryName(node);
    }

    private static string Help(XElement node, string name) => name switch
    {
        "OnEnd" => "Check reactions when the interval reaches its last frame.",
        "Keys" => "Check reactions when the player presses the selected arrow.",
        "OnFrame" => "Play a sound or check reactions at a specific animation frame.",
        "OnCollision" => "Check reactions when the runner collides with a platform or model.",
        "OnArea" or "OnTrigger" => "Check reactions when the runner enters an area. Use Area Name to match a specific area.",
        "DetectorH" or "DetectorV" => $"Check reactions when {name} touches or leaves a platform.",
        "Width" or "Height" => $"Limit this reaction to platforms whose {name.ToLowerInvariant()} falls within the chosen range.",
        "DeltaX" => "Measure from a platform corner to the contact point. Positive values are ahead of the corner.",
        "DeltaY" => "Measure from a platform corner to the contact point. Positive values are below the corner.",
        "VelosityX" => "Check the runner’s horizontal speed against the selected limits.",
        "VelosityY" => "Check the runner’s vertical speed. Negative values mean the runner is rising.",
        "Name" when node.Name.LocalName is "EventGroup" or "ReactionGroup" => "Rename this group everywhere it is used.",
        "Name" => "Rename the move and update its reactions.",
        "FileName" => "Choose the animation the runner will use.",
        "ID" => "Type the numeric ID for this move.",
        "Type" when IsEvent(node) => Number(node, name) switch
        {
            1 => $"Check reactions when {node.Name} first touches a platform.",
            2 => $"Check reactions when {node.Name} leaves a platform.",
            _ => $"Check reactions both when {node.Name} touches a platform and when it leaves."
        },
        "Type" when IsReaction(node.Parent!) => "Choose the platform detected by DetectorH, DetectorV or a direct collision.",
        "Type" => "Choose how the game treats this move.",
        "SubType" => "Choose whether this move counts as a jump or a slide.",
        "Priority" when IsReaction(node) => "When several reactions match, the highest priority wins.",
        "Priority" => "This value belongs to the move. Set reaction priority to decide which matching reaction wins.",
        "PivotNode" => "The point the game uses to line up the runner when the move starts.",
        "Loop" => "Store a loop flag in the file. For repeated playback in the editor, use Loop on the timeline.",
        "Mirror" => "Allow the move to mirror when the runner faces the other way.",
        "Binding" => "Use speed and gravity to move the runner. Turn off to follow the animation itself.",
        "FirstFrame" when IsReaction(node) => "Skip directly to this frame of the new move when the reaction starts.",
        "FirstFrame" => "First frame to play. You can also set Start on the timeline.",
        "EndFrame" => "Last frame to play. Zero uses the end of the animation.",
        "Start" => "First frame where the events in this interval are active.",
        "End" => "Last frame where the events in this interval are active.",
        "MidFrames" => "Extra steps between frames. The default is 2. The game plays 0 at the same speed as 1.",
        "Reaction" => "Choose the move that starts when this reaction wins.",
        "Reverse" => "Turn the runner around when the next move starts.",
        "Key" => "Match this arrow while the interval is active. Left and Right swap when the runner faces left.",
        "PressType" => "Vector reads only the arrow key. Legacy files may also store a press type, which has no effect on input.",
        "Frame" => "When to fire this event. Drag the diamond on the timeline to move it.",
        "Types" => "Choose which objects can trigger this collision.",
        "Corner" => "Use this platform corner as zero. Left and right swap when the runner faces left.",
        "Min" => "The smallest value that passes this condition. Remove for no lower limit.",
        "Max" => "The largest value that passes this condition. Remove for no upper limit.",
        "Safe" => "Protect the runner from platform collisions during this interval.",
        "SafeH" => "Ignore body collisions with the platform currently touching DetectorH. Other platforms can still cause a collision.",
        "SafeV" => "Ignore body collisions with the platform currently touching DetectorV. Other platforms can still cause a collision.",
        "Lock" => "Prevent the hunter from starting a catch during this interval.",
        "Action" => "Any selected action allows tutorial prompts during this interval. Clear all to turn them off.",
        "ConditionlessPlatformBound" => "Legacy setting. Use Follow Platform on a specific detector or collision to follow moving platforms.",
        "Sides" => "Only accept contacts on the selected platform edges. Left and right swap when the runner faces left.",
        "VelocityX" => "Horizontal speed. Drag the blue handle in the preview to change it.",
        "VelocityY" => "Vertical speed. Negative values move the runner up.",
        "Gravity" => "How much downward speed is added each frame. Drag the purple handle to adjust.",
        "DeltaDetectorH" => "How far DetectorH extends on each side.",
        "DeltaDetectorV" => "How far DetectorV extends above and below.",
        "AutoPositionDetectorH" => "Any positive value places DetectorH ahead of the leading foot based on speed. Zero keeps the animated position.",
        "AutoPositionDetectorV" => "Project DetectorV along the runner’s path and add this forward offset. Use −1 to follow the animation.",
        "LandingPositionDetectorH" => "Offset DetectorH along the horizontal axis on landing.",
        "LandingPositionDetectorV" => "Offset DetectorV along the vertical axis on landing.",
        "ConditionlessPlatformBoundH" => "Follow a platform when DetectorH touches it, even if no reaction matches.",
        "ConditionlessPlatformBoundV" => "Follow a platform when DetectorV touches it, even if no reaction matches.",
        "ConditionlessPlatformBoundC" => "Follow a platform on collision, even if no reaction matches.",
        "NoPlatformBoundX" => "Ignore the platform’s horizontal motion during this interval.",
        "NoPlatformBoundY" => "Ignore the platform’s vertical motion during this interval.",
        "NodesWI" => "Move these nodes straight to the next pose.",
        "SlopeH" or "SlopeV" => $"Only allow the selected slopes at Detector{name[^1]}. Uphill and downhill follow the runner’s direction.",
        "InsideH" or "InsideV" => $"Require Detector{name[^1]} to be touching a platform or clear of all platforms when this reaction is checked. Remove to allow either.",
        "AreaName" when node.Name == "Interval" => "Vector matches areas on reactions. Set Area Name on the reaction to restrict it to that area.",
        "AreaName" => "Only allow this reaction while the runner is in an area with this exact name.",
        "CornerClingH" or "CornerClingV" => $"Snap Detector{name[^1]} to this corner of the platform it touches when the reaction starts. Left and right swap when facing left.",
        "Part" => "Skip loading this animation when the game first reads the moves file.",
        "ItemName" => "Name of the item used by this move.",
        "OnEndTrigger" => "Wait to start this reaction until the runner leaves the named area.",
        "CornerCling" => "Snap DetectorV to the upper left corner of its platform at the start of the reaction. Facing left uses the upper right.",
        "PlatformAnticipationFrames" => "How many frames ahead to look for a platform.",
        _ => $"Edit the {name} value stored in moves.xml for {Caption(node)}."
    };

    private static T Tip<T>(T control, string text) where T : Control
    {
        ToolTip.SetTip(control, text.Length <= 64 ? text : new TextBlock
            { Text = text, TextWrapping = Avalonia.Media.TextWrapping.Wrap, MaxWidth = 320 });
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
            box.Items.Add(Tip(new ComboBoxItem { Content = $"Custom ({value})", IsEnabled = false },
                "This file uses an unrecognized value. Select a listed option to replace it."));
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
