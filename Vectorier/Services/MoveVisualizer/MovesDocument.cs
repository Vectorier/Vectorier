using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Vectorier.Services.Xml;

namespace Vectorier.Services.MoveVisualizer;

public sealed class MovesDocument
{
    private record Snapshot(byte[] Data, int[] Path, Action<bool>? Preview = null);
    private readonly List<Snapshot> _undo = new();
    private readonly List<Snapshot> _redo = new();
    private byte[] _saved;
    private byte[] _current;

    public XElement Root { get; private set; }
    public XElement Moves => Root.Element("Moves")!;
    public bool Dirty => !_saved.AsSpan().SequenceEqual(_current);
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public byte[] Data => _current;

    public MovesDocument(byte[] bytes)
    {
        XDocument document;
        try
        {
            document = XmlHelpers.ParseDocument(new UTF8Encoding(false, true).GetString(bytes));
        }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            document = XDocument.Load(new MemoryStream(bytes));
        }
        Root = document.Element("root") ?? throw new InvalidDataException("Expected <root> in moves.xml.");
        if (Root.Element("Moves") == null)
            throw new InvalidDataException("Missing <Moves> in moves.xml.");
        _saved = Encode();
        foreach (var legacy in Root.Descendants("OnTrigger").Where(IsEvent).ToList())
            legacy.Name = "OnArea";
        Root.Descendants("Keys").Attributes("PressType").Remove();
        foreach (var legacy in Root.Descendants().Attributes("TriggerName").ToList())
        {
            var owner = legacy.Parent!;
            if (owner.Attribute("AreaName") == null) owner.SetAttributeValue("AreaName", legacy.Value);
            legacy.Remove();
        }
        _current = Encode();
    }

    private byte[] Encode()
    {
        using var stream = new MemoryStream();
        Root.Document!.Save(stream);
        return stream.ToArray();
    }

    internal void UseSavedVersionOf(MovesDocument project) => _saved = project._saved;

    public void MarkSaved(byte[] data) => _saved = data;

    private Snapshot Capture(XElement selected) => new(_current, selected.AncestorsAndSelf()
        .Reverse().Skip(1).Select(x => x.ElementsBeforeSelf().Count()).ToArray());

    public void Edit(XElement selected, Action edit)
    {
        var before = Capture(selected);
        edit();
        SyncSounds();
        var data = Encode();
        if (data.AsSpan().SequenceEqual(_current)) return;
        Remember(before);
        _current = data;
    }

    // Preview edits share the undo order but never change moves.xml.
    public void RecordPreview(Action<bool> restore) => Remember(new Snapshot(_current, [], restore));

    private void Remember(Snapshot state)
    {
        _undo.Add(state);
        if (_undo.Count > 50) _undo.RemoveAt(0);
        _redo.Clear();
    }

    public XElement Restore(XElement selected, bool redo)
    {
        var from = redo ? _redo : _undo;
        if (from.Count == 0) return selected;
        var to = redo ? _undo : _redo;
        var state = from[^1];
        from.RemoveAt(from.Count - 1);
        if (state.Preview != null)
        {
            to.Add(state);
            state.Preview(redo);
            return selected;
        }
        to.Add(Capture(selected));
        _current = state.Data;
        Root = XmlHelpers.ParseDocument(_current).Root!;
        return state.Path.Aggregate(Root, (parent, index) => parent.Elements().ElementAt(index));
    }

    public static int Number(XElement node, string name, int fallback = 0) =>
        int.TryParse((string?)node.Attribute(name), out int n) ? n : fallback;

    public static bool IsReaction(XElement node) => node.Parent?.Name.LocalName is "ReactionGroup" or "Reactions";

    public static bool IsEvent(XElement node) =>
        node.Name != "Sound" && node.Parent?.Name.LocalName is "Interval" or "EventGroup";

    public static string[] SoundNames(XElement sound) =>
        ((string?)sound.Attribute("Name") ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries);

    public static string SoundSummary(XElement node) =>
        string.Join(" + ", node.Elements("Sound").Select(s => string.Join(" / ", SoundNames(s))));

    // One entry per file, even when several events share a set of random variations.
    private void SyncSounds()
    {
        var used = Root.Descendants("Sound").Where(s => IsEvent(s.Parent!) || s.Parent!.Name == "Interval")
            .SelectMany(SoundNames).ToHashSet(StringComparer.Ordinal);
        var list = Root.Element("Sounds");
        if (list == null)
        {
            if (used.Count == 0) return;
            list = new XElement("Sounds");
            (Root.Element("EventGroups") ?? Moves).AddBeforeSelf(list);
        }
        foreach (var entry in list.Elements("Sound").ToArray())
            if (!used.Remove((string?)entry.Attribute("Name") ?? "")) entry.Remove();
        foreach (var name in used.Order(StringComparer.Ordinal))
            list.Add(new XElement("Sound", new XAttribute("Name", name)));
    }

    public IEnumerable<string> Children(XElement node)
    {
        if (node.Parent == Moves) return ["Interval"];
        if (node.Name.LocalName is "ReactionGroup" or "Reactions" || IsEvent(node))
        {
            var targets = Moves.Elements().Select(x => x.Name.LocalName).Append("Death");
            return targets;
        }
        if (node.Name.LocalName is "Interval" or "EventGroup")
            return ["OnEnd", "Keys", "OnFrame", "DetectorH", "DetectorV", "OnCollision", "OnArea"];
        if (IsReaction(node)) return ["Width", "Height", "DeltaX", "DeltaY", "VelosityX", "VelosityY"];
        return [];
    }

    private IEnumerable<XElement> Peers(XElement node) =>
        node.Parent == Moves ? Moves.Elements() :
        IsReaction(node) ? Root.Descendants().Where(IsReaction) : Root.Descendants(node.Name);

    public IEnumerable<string> Fields(XElement node) => Peers(node).Attributes()
        .Select(a => a.Name.LocalName).Distinct().Where(name => node.Attribute(name) == null).Order();

    public XElement Create(XElement parent, string name, int frame, int last, string? file)
    {
        name = XmlConvert.VerifyNCName(name.Trim());
        if (name == "OnTrigger" && parent.Name.LocalName is "Interval" or "EventGroup") name = "OnArea";
        var child = new XElement(name);
        void Set(string key, object value) => child.SetAttributeValue(key, value);
        if (parent == Moves)
        {
            if (Moves.Element(child.Name) != null) throw new InvalidDataException("That move already exists.");
            Set("FileName", file ?? "");
            Set("PivotNode", "DetectorH");
            Set("FirstFrame", 0);
            Set("EndFrame", 0);
            Set("MidFrames", 2);
        }
        else if (parent.Name.LocalName is "Reactions" or "ReactionGroup" || (IsEvent(parent) && name is not ("Sound" or "Reactions")))
        {
            Set("FirstFrame", Number(Moves.Element(child.Name) ?? child, "FirstFrame"));
        }
        else switch (name)
        {
            case "Interval": Set("Start", frame); Set("End", Math.Max(frame, last)); break;
            case "Width": case "Height": case "DeltaX": case "DeltaY": case "VelosityX": case "VelosityY":
                Set("Type", "H"); Set("Corner", 0); break;
            case "EventGroup": case "ReactionGroup":
                string key = "New" + name;
                while (parent.Elements().Any(x => (string?)x.Attribute("Name") == key)) key += "2";
                Set("Name", key);
                break;
            case "Keys": Set("Key", "Up"); break;
            case "OnFrame": Set("Frame", frame); break;
            case "DetectorH": case "DetectorV": Set("Type", 1); break;
            case "OnCollision": Set("Types", 1); break;
        }
        if (parent.Name.LocalName is "Interval" or "EventGroup") child.Add(new XElement("Reactions"));
        return child;
    }

    public void Validate()
    {
        foreach (var section in new[] { "Config", "EventGroups", "ReactionGroups", "Moves" })
            if (Root.Elements(section).Count() != 1) throw new InvalidDataException($"Expected one <{section}>.");
        foreach (var section in new[] { "EventGroups", "ReactionGroups" })
        {
            var groups = new HashSet<string>();
            foreach (var group in Root.Element(section)!.Elements())
            {
                string? name = (string?)group.Attribute("Name");
                if (string.IsNullOrWhiteSpace(name) || !groups.Add(name))
                    throw new InvalidDataException($"Missing or duplicate group name in {section}: {name}");
            }
        }
        var names = new HashSet<XName>();
        foreach (var move in Moves.Elements())
        {
            if (!names.Add(move.Name)) throw new InvalidDataException($"Duplicate move {move.Name}.");
            if (string.IsNullOrWhiteSpace((string?)move.Attribute("PivotNode")))
                throw new InvalidDataException($"{move.Name} needs a PivotNode.");
            if (string.IsNullOrWhiteSpace((string?)move.Attribute("FileName")))
                throw new InvalidDataException($"{move.Name} needs a FileName.");
            foreach (var interval in move.Elements("Interval"))
                if (Number(interval, "Start", -1) < 0 || Number(interval, "Start") > Number(interval, "End", -1))
                    throw new InvalidDataException($"Check the interval range in {move.Name}.");
        }
    }
}
