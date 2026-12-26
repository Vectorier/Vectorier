using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Avalonia.Threading;
using Vectorier.Models.Scene;
using Vectorier.Services.Assets;
using Vectorier.ViewModels.Editor;

namespace Vectorier.Services.Collab;

/// <summary>
/// Keeps one editor's level in step with everyone else's. Local edits are spotted from the editor's change events and
/// turned into <see cref="LevelOp"/>s about single elements (identified by their SyncId); others' edits are applied
/// the same way. Platform textures are never sent: every computer rebuilds them from the platform's settings.
/// Applied edits do not become local undo steps; undo / redo re-applies the others' edits made since (see the
/// editor's history), so it only takes back your own changes.
/// </summary>
public sealed class CollabLevelSync : IDisposable
{
    private sealed record Known(string Xml, long Parent, int Index, SceneElement Instance);

    // Only unconfirmed batches need their old positions. The session drops the key on acknowledgement.
    private readonly ConditionalWeakTable<LevelOp, List<Known>> _previous = new();
    private readonly Action<List<LevelOp>> _send;
    private readonly int _userId;
    private readonly Dictionary<long, Known> _known = new();
    private readonly HashSet<SceneElement> _dirty = new();
    private readonly List<LevelOp> _remoteLog = new();
    private int _remoteOffset;
    private readonly DispatcherTimer _timer;
    private bool _structureDirty;
    private bool _anyDirty;
    private bool _applying;
    private long _counter;
    private string _knownSettings = string.Empty;
    private DateTime _lastSettingsCheck = DateTime.MinValue;
    private Dictionary<long, SceneElement>? _index;

    internal Func<bool>? WaitForHost { get; set; }

    /// <summary>Most edits from others kept for undo (older ones are dropped with the undo history).</summary>
    private const int MaxRemoteLog = 50000;

    public CollabLevelSync(EditorViewModel editor, int userId, Action<List<LevelOp>> send)
    {
        Editor = editor;
        _userId = userId;
        _send = send;
        // The editor can host again without reopening the level.
        foreach (var element in editor.Document.AllElements())
            ReserveId(element.SyncId);
        editor.ElementChanged += OnElementChanged;
        editor.StructureChanged += OnStructureChanged;
        editor.RemoteEditCount = () => _remoteOffset + _remoteLog.Count;
        editor.ReapplyRemoteEditsSince = ReapplySince;
        // 20 times a second: drags are seen live by the others.
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Background, (_, _) =>
        {
            if (WaitForHost?.Invoke() != true)
                Flush();
        });
        _timer.Start();
    }

    public EditorViewModel Editor { get; }

    public void Dispose()
    {
        _timer.Stop();
        Editor.ElementChanged -= OnElementChanged;
        Editor.StructureChanged -= OnStructureChanged;
        Editor.RemoteEditCount = null;
        Editor.ReapplyRemoteEditsSince = null;
    }

    // ================= IDS ================= //

    /// <summary>Gives every element of the level a SyncId (the host does this for the whole level when it starts).</summary>
    public void AssignIds()
    {
        foreach (var element in Editor.Document.AllElements())
        {
            if (element.SyncId == 0 && !IsTile(element))
                element.SyncId = NewId();
        }
    }

    private void ReserveId(long id)
    {
        if ((id >> 40) == _userId + 1)
            _counter = Math.Max(_counter, id & ((1L << 40) - 1));
    }

    private long NewId() => ((long)(_userId + 1) << 40) | ++_counter;

    private static bool IsTile(SceneElement element) => element is ImageElement { SurfaceOwner: not 0 };

    // ================= LOCAL CHANGES ================= //

    private void OnElementChanged(SceneElement element, string? property)
    {
        // Dynamic Editor playback / scrubbing poses stay on this computer (sending them flooded the connection).
        if (_applying || Editor.Dynamics.IsPosing)
            return;
        _dirty.Add(element);
        _anyDirty = true;
    }

    private void OnStructureChanged()
    {
        if (_applying)
            return;
        _index = null;
        AssignIds();
        _structureDirty = true;
        _anyDirty = true;
    }

    /// <summary>Sends what changed since the last call (also called before applying others' edits).</summary>
    public void Flush()
    {
        bool settingsDue = DateTime.UtcNow - _lastSettingsCheck > TimeSpan.FromSeconds(1);
        if (!_anyDirty && !settingsDue)
            return;
        List<LevelOp> ops;
        // Elements bound in the Dynamic Editor are shared at their rest pose, never at a previewed one.
        using (NeedsRestPose() ? Editor.Dynamics.SuspendPreview() : null)
            ops = Diff(settingsDue || _anyDirty);
        _anyDirty = false;
        _structureDirty = false;
        _dirty.Clear();
        if (ops.Count > 0)
            _send(ops);
    }

    /// <summary>The next pass serializes an element the Dynamic Editor is previewing (a full pass looks at every element).</summary>
    private bool NeedsRestPose()
    {
        var dynamics = Editor.Dynamics;
        if (!dynamics.IsBound)
            return false;
        if (_structureDirty || _known.Count == 0)
            return true;
        foreach (var element in _dirty)
            if (dynamics.IsTracked(element))
                return true;
        return false;
    }

    private List<LevelOp> Diff(bool checkSettings)
    {
        var ops = new List<LevelOp>();
        var seen = new HashSet<long>();
        bool onlyRemovals = true;
        var previousPositions = new List<Known>();
        var writer = Editor.CollabWriter();

        void Walk(IList<SceneElement> list, long parent)
        {
            int index = 0, oldIndex = 0, previous = -1;
            bool reordered = false;
            foreach (var element in list)
            {
                if (IsTile(element))
                    continue;
                if (element.SyncId == 0)
                    element.SyncId = NewId();
                long id = element.SyncId;
                seen.Add(id);
                _known.TryGetValue(id, out var known);
                bool needXml = known == null || !ReferenceEquals(known.Instance, element) || _dirty.Contains(element);
                string xml = needXml ? Serialize(writer, element) : known!.Xml;
                // Inserting a copy already shifts the siblings behind it.
                bool changed = known == null || known.Xml != xml || known.Parent != parent;
                if (changed || known!.Index <= previous)
                    onlyRemovals = false;
                if (known != null && known.Parent == parent)
                {
                    if (known.Index != oldIndex++)
                        reordered = true;
                    previous = known.Index;
                }
                if (changed || reordered)
                {
                    if (_userId != 0 && known != null)
                        previousPositions.Add(known);
                    ops.Add(new LevelOp(known == null ? "insert" : "set", id, parent, index, xml));
                }
                if (needXml || known!.Parent != parent || known.Index != index)
                    _known[id] = new Known(xml, parent, index, element);
                if (element is ObjectElement obj)
                    Walk(obj.Children, id);
                index++;
            }
        }

        // Only a structure change can add, remove or move elements; otherwise just the changed ones are looked at.
        if (_structureDirty || _known.Count == 0)
        {
            Walk(Editor.Document.Roots, 0);
            // Undoing a duplicate only needs the remove, even in the middle of a long list.
            if (onlyRemovals)
            {
                ops.Clear();
                previousPositions.Clear();
            }
            foreach (var removed in _known.Keys.Where(k => !seen.Contains(k)).ToList())
            {
                if (_userId != 0)
                    previousPositions.Add(_known[removed]);
                _known.Remove(removed);
                ops.Add(new LevelOp("remove", removed, 0, 0, null));
            }
        }
        else
        {
            foreach (var element in _dirty)
            {
                if (IsTile(element) || element.SyncId == 0 || !_known.TryGetValue(element.SyncId, out var known) || !ReferenceEquals(known.Instance, element))
                    continue;
                string xml = Serialize(writer, element);
                if (xml != known.Xml)
                {
                    ops.Add(new LevelOp("set", element.SyncId, known.Parent, known.Index, xml));
                    _known[element.SyncId] = known with { Xml = xml };
                }
            }
        }

        if (checkSettings)
        {
            _lastSettingsCheck = DateTime.UtcNow;
            string settings = SerializeSettings(writer, Editor.Document.Settings);
            if (settings != _knownSettings)
            {
                _knownSettings = settings;
                ops.Add(new LevelOp("settings", 0, 0, 0, settings));
            }
        }
        if (_userId != 0 && ops.Count > 0)
            _previous.Add(ops[0], previousPositions);
        _index = null;
        return ops;
    }

    // ================= SERIALIZING ================= //

    /// <summary>
    /// Collaboration-only marker sent after an element's XML: its Layer and Order in Layer. Neither is part of the
    /// element's own XML (in a level file the layer is the &lt;Track&gt; Object holding it and the order is the write
    /// order), so without it both were lost on the way. Never written to files.
    /// </summary>
    private const string SyncTag = "VectorierSync";

    /// <summary>
    /// One element without its children (an Object's children are elements of their own); a platform's surface
    /// settings, the layer and the order in layer ride along.
    /// </summary>
    private static string Serialize(Xml.SceneXmlWriter writer, SceneElement element)
    {
        var node = writer.WriteElement(element);
        string xml;
        if (node is XElement x)
        {
            if (element is ObjectElement)
                x.Element("Content")?.Remove();
            if (element is PlatformElement { Surface: { } surface })
                x.SetAttributeValue("vectorierSurface", $"{surface.Type},{surface.Floor},{surface.LeftWall},{surface.RightWall},{surface.Seed}");
            xml = x.ToString(SaveOptions.DisableFormatting);
        }
        else
        {
            xml = node?.ToString(SaveOptions.DisableFormatting) ?? string.Empty;
        }

        // A separate marker (not an attribute) so comments and unknown elements carry them too.
        bool defaultLayer = string.IsNullOrEmpty(element.Layer) || element.Layer == Layers.Default;
        if (!defaultLayer || element.Order != 0)
        {
            var sync = new XElement(SyncTag);
            if (!defaultLayer)
                sync.SetAttributeValue("Layer", element.Layer);
            if (element.Order != 0)
                sync.SetAttributeValue("Order", element.Order.ToString(System.Globalization.CultureInfo.InvariantCulture));
            xml += sync.ToString(SaveOptions.DisableFormatting);
        }
        return xml;
    }

    private static string SerializeSettings(Xml.SceneXmlWriter writer, LevelSettings settings)
    {
        var doc = new SceneDocument { Settings = settings };
        var root = writer.WriteLevel(doc).Root!;
        root.Element("Track")?.Remove();
        return root.ToString(SaveOptions.DisableFormatting);
    }

    private SceneElement? Parse(LevelOp op)
    {
        if (string.IsNullOrEmpty(op.Xml))
            return null;
        try
        {
            var wrapper = XElement.Parse("<Content>" + op.Xml + "</Content>");
            var sync = wrapper.Element(SyncTag);
            sync?.Remove();
            var element = Editor.CollabReader.ReadContent(wrapper).FirstOrDefault();
            if (element == null)
                return null;
            // No marker: the default layer and order (the reader already gave the element those).
            element.Layer = sync?.Attribute("Layer")?.Value is { Length: > 0 } layer ? layer : Layers.Default;
            element.Order = Num.ParseInt(sync?.Attribute("Order")?.Value);
            if (element is PlatformElement platform && wrapper.Elements().FirstOrDefault()?.Attribute("vectorierSurface")?.Value is { } surface)
            {
                var parts = surface.Split(',');
                if (parts.Length == 5 && Enum.TryParse<PlatformSurfaceType>(parts[0], out var type))
                {
                    platform.Surface = new PlatformSurfaceSettings(type, bool.Parse(parts[1]), bool.Parse(parts[2]), bool.Parse(parts[3]), int.Parse(parts[4]));
                    platform.SurfaceBuiltKey = null;
                }
                platform.ExtraAttributes.Remove("vectorierSurface");
            }
            return element;
        }
        catch
        {
            return null;
        }
    }

    // ================= SNAPSHOT ================= //

    /// <summary>Host: the whole level as "set" operations in tree order, plus the settings.</summary>
    public List<LevelOp> Snapshot()
    {
        Flush();
        // A joining participant gets the elements the Dynamic Editor is previewing at their rest pose.
        using var rest = Editor.Dynamics.SuspendPreview();
        var writer = Editor.CollabWriter();
        var ops = new List<LevelOp> { new("settings", 0, 0, 0, SerializeSettings(writer, Editor.Document.Settings)) };
        void Walk(IList<SceneElement> list, long parent)
        {
            int index = 0;
            foreach (var element in list)
            {
                if (IsTile(element))
                    continue;
                ops.Add(new LevelOp("set", element.SyncId, parent, index, _known.TryGetValue(element.SyncId, out var k) ? k.Xml : Serialize(writer, element)));
                if (element is ObjectElement obj)
                    Walk(obj.Children, element.SyncId);
                index++;
            }
        }
        Walk(Editor.Document.Roots, 0);
        return ops;
    }

    /// <summary>Participant: replaces the level with the host's.</summary>
    public void LoadSnapshot(List<LevelOp> ops, IEnumerable<LevelOp>? pending = null)
    {
        _applying = true;
        try
        {
            using (Editor.SuppressTracking())
            {
                Editor.ClearSelection();
                Editor.Document.Roots.Clear();
                _known.Clear();
                _remoteLog.Clear();
                _remoteOffset = 0;
                _index = null;
                foreach (var op in ops)
                {
                    ReserveId(op.Id);
                    ApplyOne(op);
                }
                if (pending != null)
                {
                    ReplayPending(pending.ToList(), null);
                }
            }
        }
        finally
        {
            _applying = false;
        }
        AfterApply();
        Editor.ResetHistoryAfterCollabLoad();
        _dirty.Clear();
        _anyDirty = false;
        _structureDirty = false;
    }

    // ================= APPLYING OTHERS' EDITS ================= //

    /// <summary>Applies edits made by someone else (already in their final order).</summary>
    public void ApplyRemote(IReadOnlyList<LevelOp> ops, IEnumerable<LevelOp>? pending = null)
    {
        if (ops.Count == 0)
            return;
        _applying = true;
        try
        {
            using (Editor.SuppressTracking())
            {
                var local = pending?.ToList();
                var copies = local == null ? null : UndoPending(local);
                _remoteLog.AddRange(ops);
                if (_remoteLog.Count > MaxRemoteLog)
                {
                    int dropped = _remoteLog.Count - MaxRemoteLog;
                    _remoteOffset += dropped;
                    _remoteLog.RemoveRange(0, dropped);
                }
                foreach (var op in ops)
                    ApplyOne(op);
                if (local != null)
                    ReplayPending(local, copies);
            }
        }
        finally
        {
            _applying = false;
        }
        AfterApply();
    }

    // The host counted siblings before our pending inserts, moves and deletes.
    // Restore each batch in reverse, then replay it after the host's edits.
    private Dictionary<long, SceneElement> UndoPending(List<LevelOp> pending)
    {
        var copies = new Dictionary<long, SceneElement>();
        for (int i = pending.Count - 1; i >= 0; i--)
        {
            var op = pending[i];
            if (op.Kind == "insert" && Find(op.Id) is { } copy)
            {
                copies[op.Id] = copy;
                Detach(copy);
                _known.Remove(op.Id);
            }
            if (!_previous.TryGetValue(op, out var positions) || positions.Count == 0)
                continue;

            foreach (var old in positions)
            {
                long id = old.Instance.SyncId;
                if (Find(id) is { } current)
                    Detach(current);
                _known[id] = old;
            }
            foreach (var old in positions.OrderBy(k => k.Index))
            {
                var parent = old.Parent == 0 ? null : _known.GetValueOrDefault(old.Parent)?.Instance as ObjectElement;
                if (old.Parent != 0 && parent == null)
                    continue;
                Insert(old.Instance, parent, parent?.Children ?? Editor.Document.Roots, old.Index);
            }
            _index = null;
        }
        _index = null;
        return copies;
    }

    private void ReplayPending(List<LevelOp> pending, Dictionary<long, SceneElement>? copies)
    {
        for (int i = 0; i < pending.Count;)
        {
            int end = i + 1;
            while (end < pending.Count && !_previous.TryGetValue(pending[end], out _))
                end++;
            if (_previous.TryGetValue(pending[i], out var positions))
            {
                if (positions.Count > 0 || pending[i].Kind is "remove" or "set")
                    RefreshPositions();
                positions.Clear();
                for (int j = i; j < end; j++)
                {
                    var op = pending[j];
                    if (op.Kind is "remove" or "set" && _known.TryGetValue(op.Id, out var known))
                        positions.Add(known);
                }
            }
            while (i < end)
                ApplyOne(pending[i++], copies: copies);
        }
    }

    private void ReapplySince(int mark)
    {
        if (mark < 0 || mark >= _remoteOffset + _remoteLog.Count)
            return;
        mark = Math.Max(0, mark - _remoteOffset);
        _applying = true;
        try
        {
            _index = null;
            // What is known to be shared stays as it was: the restored elements are compared with it on the next
            // pass, so the undo reaches the others (replaying an op must not count as "already sent").
            foreach (var op in _remoteLog.Skip(mark).ToList())
                ApplyOne(op, updateKnown: false);
        }
        finally
        {
            _applying = false;
        }
        // The restored elements are new instances: compare them all on the next pass.
        _structureDirty = true;
        _anyDirty = true;
    }

    private void RefreshPositions()
    {
        // Remember the new positions before the next local edit, or we send the shifts back.
        void Refresh(IList<SceneElement> siblings, long parent)
        {
            int index = 0;
            foreach (var element in siblings)
            {
                if (IsTile(element))
                    continue;
                long id = element.SyncId;
                if (_known.TryGetValue(id, out var known) && (known.Index != index || known.Parent != parent))
                    _known[id] = known with { Parent = parent, Index = index };
                if (element is ObjectElement obj)
                    Refresh(obj.Children, id);
                index++;
            }
        }

        Refresh(Editor.Document.Roots, 0);
    }

    private void AfterApply()
    {
        RefreshPositions();
        _applying = true;
        try
        {
            Editor.RaiseStructureChanged();
        }
        finally
        {
            _applying = false;
        }
        Editor.SceneChangedByCollab();
    }

    private SceneElement? Find(long id)
    {
        if (id == 0)
            return null;
        if (_index == null)
        {
            _index = new Dictionary<long, SceneElement>();
            foreach (var e in Editor.Document.AllElements())
                if (e.SyncId != 0)
                    _index[e.SyncId] = e;
        }
        return _index.TryGetValue(id, out var found) ? found : null;
    }

    private void ApplyOne(LevelOp op, bool updateKnown = true, Dictionary<long, SceneElement>? copies = null)
    {
        switch (op.Kind)
        {
            case "settings":
                ApplySettings(op.Xml);
                break;
            case "remove":
                {
                    if (updateKnown)
                        _known.Remove(op.Id);
                    var element = Find(op.Id);
                    if (element == null)
                        return;
                    var siblings = element.Parent?.Children ?? Editor.Document.Roots;
                    if (element is PlatformElement platform)
                    {
                        foreach (var tile in siblings.OfType<ImageElement>().Where(t => t.SurfaceOwner == platform.Id).ToList())
                            Detach(tile);
                    }
                    Detach(element);
                    if (element is ObjectElement)
                        _index = null;
                    else
                        _index!.Remove(op.Id);
                    break;
                }
            case "insert":
            case "set":
                {
                    if (op.Id == 0)
                        return;
                    var proto = Parse(op);
                    if (proto == null)
                        return;
                    IList<SceneElement> siblings;
                    ObjectElement? parent = null;
                    if (op.Parent == 0)
                    {
                        siblings = Editor.Document.Roots;
                    }
                    else if (Find(op.Parent) is ObjectElement p)
                    {
                        parent = p;
                        siblings = p.Children;
                    }
                    else
                    {
                        return; // its parent is gone
                    }

                    var element = Find(op.Id);
                    if (element == null)
                    {
                        if (copies != null && copies.Remove(op.Id, out var copy))
                        {
                            element = copy;
                            element.CopyPropertiesFrom(proto);
                        }
                        else
                        {
                            element = proto;
                        }
                        element.SyncId = op.Id;
                        Insert(element, parent, siblings, op.Index);
                        _index![op.Id] = element;
                    }
                    else
                    {
                        // Concurrent moves must never put an object inside itself.
                        for (var ancestor = parent; ancestor != null; ancestor = ancestor.Parent)
                            if (ReferenceEquals(ancestor, element))
                                return;
                        bool expanded = element.IsExpanded;
                        element.CopyPropertiesFrom(proto);
                        element.IsExpanded = expanded;
                        var current = element.Parent?.Children ?? Editor.Document.Roots;
                        if (!ReferenceEquals(current, siblings) || SyncedIndex(current, element) != op.Index)
                        {
                            Detach(element);
                            Insert(element, parent, siblings, op.Index);
                        }
                    }
                    if (element is PlatformElement { Surface: not null } surfaced)
                        Editor.RequestSurfaceRebuild(surfaced);
                    if (updateKnown)
                        _known[op.Id] = new Known(op.Xml ?? string.Empty, op.Parent, op.Index, element);
                    break;
                }
        }
    }

    private void Detach(SceneElement element)
    {
        if (element.Parent is { } parent)
            parent.RemoveChild(element);
        else
            Editor.Document.Roots.Remove(element);
    }

    /// <summary>Position among the synced siblings (platform textures are not counted).</summary>
    private static int SyncedIndex(IList<SceneElement> siblings, SceneElement element)
    {
        int index = 0;
        foreach (var e in siblings)
        {
            if (ReferenceEquals(e, element))
                return index;
            if (!IsTile(e))
                index++;
        }
        return -1;
    }

    private void Insert(SceneElement element, ObjectElement? parent, IList<SceneElement> siblings, int syncedIndex)
    {
        // The real list index of the synced sibling now at that position (textures in between are skipped).
        int real = siblings.Count, count = 0;
        for (int i = 0; syncedIndex < siblings.Count && i < siblings.Count; i++)
        {
            if (IsTile(siblings[i]))
                continue;
            if (count == syncedIndex)
            {
                real = i;
                break;
            }
            count++;
        }
        if (parent != null)
            parent.AddChild(element, real);
        else
        {
            element.Parent = null;
            Editor.Document.Roots.Insert(Math.Min(real, Editor.Document.Roots.Count), element);
        }
    }

    private void ApplySettings(string? xml)
    {
        if (string.IsNullOrEmpty(xml))
            return;
        try
        {
            var root = XElement.Parse(xml);
            root.Add(new XElement("Track"));
            var settings = Editor.CollabReader.ReadLevel(new XDocument(root), Editor.Document.LevelName).Settings;
            _knownSettings = xml;
            Editor.ApplyCollabSettings(settings);
        }
        catch
        {
            // Unreadable settings are ignored; the next change resends them.
        }
    }

    // ================= PRESENCE HELPERS ================= //

    /// <summary>The element with this SyncId, if it is in the level.</summary>
    public SceneElement? FindElement(long id) => Find(id);
}
