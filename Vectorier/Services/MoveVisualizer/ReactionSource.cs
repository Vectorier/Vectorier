using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Vectorier.Gameplay.Animation;
using Vectorier.Gameplay.Animation.Events;
using Vectorier.Gameplay.Audio;
using Vectorier.Gameplay.Rl;
using Vectorier.Services.Game;
using static Vectorier.Services.MoveVisualizer.MovesDocument;

namespace Vectorier.Services.MoveVisualizer;

internal sealed record ReactionSource(XElement Interval, XElement Event, XElement Reaction)
{
    public XElement Move => Interval.Parent!;
    public int First => Number(Reaction, "FirstFrame");
    public int Start => Number(Interval, "Start");
    public int End => Number(Interval, "End");

    // The game appends group events after local events, with reactions in XML order.
    public static IEnumerable<ReactionSource> Find(MovesDocument document, XElement target)
    {
        var groups = document.Root.Element("EventGroups")?.Elements().ToLookup(GroupName);
        var reactions = document.Root.Element("ReactionGroups")?.Elements().ToLookup(GroupName);
        foreach (var interval in document.Moves.Elements().Elements("Interval"))
        {
            foreach (var parent in Parents(interval, groups))
            foreach (var evt in parent.Elements().Where(IsEvent))
            {
                if (evt.Element("Reactions") is { } local)
                    foreach (var reaction in local.Elements(target.Name))
                        yield return new(interval, evt, reaction);
                if (evt.Name.LocalName is not ("Keys" or "OnEnd" or "DetectorH" or "DetectorV")) continue;
                foreach (var group in References(evt, reactions))
                foreach (var reaction in group.Elements(target.Name))
                    yield return new(interval, evt, reaction);
            }
        }

        static string GroupName(XElement x) => (string?)x.Attribute("Name") ?? "";
        static IEnumerable<XElement> Parents(XElement x, ILookup<string, XElement>? lookup) =>
            References(x, lookup).Prepend(x);
        static IEnumerable<XElement> References(XElement x, ILookup<string, XElement>? lookup)
        {
            if (lookup == null || x.Attribute("Groups") is not { } groups) yield break;
            foreach (var name in groups.Value.Split('|'))
            foreach (var group in lookup[name])
                yield return group;
        }
    }

    private AnimationEvent RuntimeEvent(AnimationInfo info)
    {
        var interval = info.Intervals[Interval.ElementsBeforeSelf("Interval").Count()];
        IEnumerable<AnimationEvent> events = Event.Name.LocalName switch
        {
            "Keys" => interval.KeyEvents,
            "OnEnd" => interval.EndEvents,
            "OnFrame" => interval.FrameEvents,
            "OnArea" or "OnTrigger" => interval.AreaEvents,
            "DetectorH" => interval.DetectorHEvents,
            "DetectorV" => interval.DetectorVEvents,
            "OnCollision" => interval.CollisionEvents,
            _ => throw new InvalidDataException($"Unsupported event {Event.Name}.")
        };
        var group = Event.Parent!.Name == "EventGroup" ? (string?)Event.Parent.Attribute("Name") : null;
        return events.Where(e => e.Param.EventGroup == group && e.Param.XmlName == Event.Name.LocalName)
            .ElementAt(Event.ElementsBeforeSelf(Event.Name).Count());
    }

    internal (AnimationEvent Event, AnimationReaction Reaction) Resolve(AnimationInfo info)
    {
        var evt = RuntimeEvent(info);
        var group = Reaction.Parent!.Name == "ReactionGroup" ? (string?)Reaction.Parent.Attribute("Name") : null;
        var list = group == null ? evt.Reaction : AnimationGroup.GetGroup(group).Reactions;
        return (evt, list[Reaction.ElementsBeforeSelf().Count()]);
    }

    internal AnimationEventType Kind => Event.Name.LocalName switch
    {
        "Keys" => AnimationEventType.Controller,
        "OnEnd" => AnimationEventType.OnEnd,
        "OnFrame" => AnimationEventType.OnFrame,
        "OnArea" or "OnTrigger" => AnimationEventType.OnArea,
        "OnCollision" => AnimationEventType.OnCollision,
        _ => Number(Event, "Type") == 2 ? AnimationEventType.DetectorOff : AnimationEventType.DetectorOn
    };
}

public sealed partial class GameplaySession
{
    // First try the real event. For a blocked branch, replay to its cue and audition just that reaction.
    internal bool EnterReaction(ReactionSource source, Action restart, int cue)
    {
        const int maxTicks = 60 * 30;
        var mixer = GameAudio.Mixer;
        bool silent = mixer.SuppressPlayback;
        var sound = _model!.ControllerAnimations.PreviewSound;
        try
        {
            mixer.SuppressPlayback = true;
            _model.ControllerAnimations.PreviewSound = null;
            var (evt, reaction) = source.Resolve(_model.ControllerAnimations.Animation);
            bool pressed = false;
            for (int i = 0; i < maxTicks && MoveName == source.Move.Name.LocalName && CurrentFrame <= source.End; i++)
            {
                if (!pressed && source.Kind == AnimationEventType.Controller && CurrentFrame >= cue &&
                    Enum.TryParse<KeyboardKey>((string?)source.Event.Attribute("Key"), out var key))
                {
                    Press(key);
                    pressed = true;
                }
                Tick();
                if (LastReaction is not { } trace) continue;
                if (trace.Reaction == reaction && trace.Event == evt && trace.EventType == source.Kind &&
                    trace.FromFrame >= source.Start && trace.FromFrame <= source.End)
                {
                    while (_model.DelayReaction == reaction && MoveName != null && ++i < maxTicks) Tick();
                    if (MoveName == reaction.Name && _model.DelayReaction == null) return true;
                }
                break;
            }

            restart();
            _model!.ControllerAnimations.PreviewSound = null;
            for (int i = 0; i < maxTicks && MoveName != null && CurrentFrame < cue && LastReaction == null; i++)
                Tick();
            if (LastReaction != null || MoveName == null || CurrentFrame < cue || CurrentFrame > source.End)
                throw new InvalidDataException($"{source.Move.Name} ended before frame {cue}. Check the course or choose another source.");
            using (GameHost.Invariant())
            {
                _model.ControllerAnimations.PlayReaction(reaction, source.Kind);
                // An area exit normally releases this reaction in ModelHuman.CheckDelayAction.
                if (_model.DelayReaction == reaction)
                {
                    _model.PlayAnimation(reaction);
                    _model.DelayReaction = null!;
                }
            }
            if (MoveName != reaction.Name || _model.DelayReaction != null)
                throw new InvalidDataException($"Could not start {reaction.Name} at this event.");
            return false;
        }
        finally
        {
            mixer.SuppressPlayback = silent;
            if (_model != null) _model.ControllerAnimations.PreviewSound = sound;
            ResumeClock();
        }
    }
}
