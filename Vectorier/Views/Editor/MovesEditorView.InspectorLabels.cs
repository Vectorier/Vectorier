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
        "Regular Moves.",
        "When Use Speed & Gravity is on, it will preserve the speed and momentum of the Runner. Use this for In-Air Move.",
        "Count this move as a trick when a reaction starts it.",
        "Mark this move as a gadget, like DoubleJump.",
        "Start an arrest when a hunter catches the runner."
    ];

    private static readonly string[] SubtypeTips =
    [
        "Do not count this as a jump or slide.",
        "Count this move as a jump in statistics.",
        "Count this move as a slide in statistics."
    ];

    // PrimitiveAnimated covers both animated and static models.
    private static readonly string[] CollisionTypes = ["Platform", "Physics Model", "Animated / Static Model"];

    private static string Friendly(string name) => name switch
    {
        "OnEnd" => "On End", "OnFrame" => "At Frame", "Keys" => "Arrow Key", "OnCollision" => "Collision",
        "OnArea" => "Area",
        "VelosityX" or "VelocityX" => "Horizontal Speed", "VelosityY" or "VelocityY" => "Vertical Speed",
        "DeltaX" => "Horizontal Distance", "DeltaY" => "Vertical Distance",
        "Binding" => "Use Speed & Gravity", "MidFrames" => "In-Between Frames", "FirstFrame" or "Start" => "Start Frame",
        "End" or "EndFrame" => "End Frame", "PivotNode" => "Pivot Node", "SubType" => "Subtype",
        "FileName" => "Animation", "Min" => "Minimum", "Max" => "Maximum", "Types" => "Collides With",
        "SafeH" => "SafeH", "SafeV" => "SafeV", "Action" => "Allow Tutorial Area", "NodesWI" => "Snap Nodes",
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

    private static string CollisionSource(XElement node) => (string?)node.Attribute("Type") switch
    {
        "H" => "DetectorH",
        "V" => "DetectorV",
        "C" => "Runner",
        _ => "detector"
    };

    private static string Help(XElement node, string name) => name switch
    {
        "OnEnd" => "Play Reactions when the Interval ends.",
        "Keys" => "Play Reactions when the arrow key is pressed.",
        "OnFrame" => "Play Reactions on this frame.",
        "OnCollision" => "Play Reactions when the Runner hits a platform or model.",
        "OnArea" => "Play Reactions only when the Runner is in the Area.",
        "DetectorH" or "DetectorV" => $"Play Reactions when {name} touches or leaves a platform.",
        "Width" or "Height" => $"Set the platform {name.ToLowerInvariant()} required for this reaction.",
        "DeltaX" or "DeltaY" => $"Distance from the corner to where the {CollisionSource(node)} has collided.",
        "VelosityX" => "Set the horizontal speed required for this reaction.",
        "VelosityY" => "Set the required vertical speed.",
        "Name" when node.Name.LocalName is "EventGroup" or "ReactionGroup" => "Rename this group everywhere it is used.",
        "Name" => "Rename the move and update its reactions.",
        "Preview from" => "Preview this move after another move.",
        "FileName" => "Choose the animation file for this move.",
        "ID" => "Enter a move ID of 0 or higher. Use 0 for Normal Moves, and anything else for Tricks.",
        "Type" when IsEvent(node) => Number(node, name) switch
        {
            1 => $"Play reactions when {node.Name} first touches a platform.",
            2 => $"Play reactions when {node.Name} leaves a platform.",
            _ => $"Play reactions when {node.Name} touches or leaves a platform."
        },
        "Type" when IsReaction(node.Parent!) => "Choose which detector or collision to use for this condition.",
        "Type" => "Choose how the game treats this move.",
        "SubType" => "Choose how this move counts in statistics.",
        "Priority" when IsReaction(node) => "The highest priority wins when multiple reactions match.",
        "Priority" => "Set move's priority.",
        "PivotNode" => "Runner will align to this node when the move starts.",
        "Loop" => "Mark this move to loop in the game file.",
        "Mirror" => "Flip the move when the runner faces the other way.",
        "Binding" => "Use Speed and Gravity for Movement.",
        "FirstFrame" when IsReaction(node) => "Start the next move at this frame.",
        "FirstFrame" => "Start the animation at this frame.",
        "EndFrame" => "Stop at this frame.",
        "Start" => "First frame when these events can occur.",
        "End" => "Last frame when these events can occur.",
        "MidFrames" => "Interpolation between keyframes. Use 2 if you animated the animation in 20 FPS.",
        "Reaction" => "Choose the move this reaction starts.",
        "Reverse" => "Turn the runner around when the next move starts.",
        "Key" => "Choose an arrow key.",
        "Frame" => "Set the event frame or drag its diamond on the timeline.",
        "Types" => "Choose which objects cause a collision event.",
        "Corner" => "Measure from this corner.",
        "Min" => "Lowest value allowed by this condition.",
        "Max" => "Highest value allowed by this condition.",
        "Safe" => "Player will not die from platform collision during this interval.",
        "SafeH" => "Player will not die from platform collision, if DetectorH touches the platform.",
        "SafeV" => "Player will not die from platform collision touching, if DetectorV touches the platform.",
        "Lock" => "Stop the Hunter from Tasing the Runner during this Interval.",
        "Action" => "Allow tutorial prompts to show up during this interval.",
        "ConditionlessPlatformBound" => "Legacy option for following moving platforms.",
        "Sides" => "Allow contact on these edges. Left and right swap when facing left.",
        "VelocityX" => "Set the runner’s horizontal speed.",
        "VelocityY" => "Set the runner's vertical speed.",
        "Gravity" => "Gravity that will be applied to the Runner's Vertical Speed.",
        "DeltaDetectorH" => "How far DetectorH extends.",
        "DeltaDetectorV" => "How far DetectorV extends.",
        "AutoPositionDetectorH" => "Positive values place DetectorH ahead of the foot based on speed.",
        "AutoPositionDetectorV" => "Offset DetectorV along the runner’s path.",
        "LandingPositionDetectorH" => "Move DetectorH left or right on landing.",
        "LandingPositionDetectorV" => "Move DetectorV up or down on landing.",
        "ConditionlessPlatformBoundH" => "Runner will Follow a platform when DetectorH touches it.",
        "ConditionlessPlatformBoundV" => "Runner will Follow a platform when DetectorV touches it.",
        "ConditionlessPlatformBoundC" => "Runner will Follow a platform on collision.",
        "NoPlatformBoundX" => "Ignore horizontal platform motion during this interval.",
        "NoPlatformBoundY" => "Ignore vertical platform motion during this interval.",
        "NodesWI" => "Snap these nodes to the next pose without blending.",
        "SlopeH" or "SlopeV" => $"Choose slopes for Detector{name[^1]} based on the runner’s direction.",
        "InsideH" or "InsideV" => $"Choose whether Detector{name[^1]} must touch a platform for this reaction.",
        "AreaName" when node.Name == "Interval" => "Runner must be inside this AreaName in order for reaction to play.",
        "AreaName" => "Allow this reaction only inside an area with this exact name.",
        "CornerClingH" or "CornerClingV" => $"Snap Detector{name[^1]} to this corner.",
        "Part" => "Skip this animation when the moves file first loads.",
        "ItemName" => "Name of the item used by this move or tricks.",
        "OnEndTrigger" => "Start this reaction when the runner leaves the named area.",
        "CornerCling" => "Snap DetectorV to the top left corner. Use this for climbing animation.",
        "PlatformAnticipationFrames" => "How far ahead to check for platforms, in frames.",
        _ => $"Edit {Friendly(name)} for {Caption(node)}."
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
                "Unknown value. Choose an option to replace it."));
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
