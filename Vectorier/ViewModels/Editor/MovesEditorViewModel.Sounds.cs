using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Xml.Linq;
using Vectorier.Gameplay.Audio;
using Vectorier.Services;
using Vectorier.Services.Game;
using Vectorier.Services.IO;
using static Vectorier.Services.MoveVisualizer.MovesDocument;

namespace Vectorier.ViewModels.Editor;

public sealed partial class MovesEditorViewModel
{
    private readonly SortedDictionary<string, string> _soundFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SoundData> _clips = new(StringComparer.OrdinalIgnoreCase);
    private int _soundRequest, _soundTick;
    public IReadOnlyCollection<string> Sounds => _soundFiles.Keys;

    private async Task LoadSoundsAsync()
    {
        var fs = AppServices.FileSystem;
        string folder = VPath.Combine(project.Path, "sounds");
        try
        {
            if (!await fs.DirectoryExistsAsync(folder)) return;
            foreach (var file in await fs.GetFilesAsync(folder))
            {
                if (!VPath.HasExtension(file, ".wav", ".mp3", ".ogg")) continue;
                string name = VPath.GetFileNameWithoutExtension(file);
                if (string.IsNullOrWhiteSpace(name) || name.StartsWith('.') || name.Contains('|')) continue;
                if (VPath.HasExtension(file, ".wav")) _soundFiles[name] = file;
                else _soundFiles.TryAdd(name, file);
            }
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine("[Moves Editor] sounds: " + ex.Message); }
    }

    public bool CanPreviewSound(string name) =>
        _soundFiles.TryGetValue(name, out string? path) && VPath.HasExtension(path, ".wav");

    public async Task PreviewSoundAsync(string name)
    {
        if (!CanPreviewSound(name)) return;
        int request = _soundRequest;
        try
        {
            if (!Playing) await _pendingLoad;
            if (_closed || request != _soundRequest) return;
            if (!_clips.TryGetValue(name, out var clip))
            {
                var data = await AppServices.FileSystem.ReadAllBytesAsync(_soundFiles[name]);
                if (_closed || request != _soundRequest) return;
                clip = SoundData.FromWav(name, data);
                if (clip == null) { Status = $"Can't decode {name}.wav"; return; }
                _clips[name] = clip;
            }
            _ = GameHost.Current; // Sets up audio even if no level has been played.
            GameAudio.Start();
            GameAudio.Mixer.Play(clip);
        }
        catch (Exception ex) { Status = ex.Message; }
    }

    private void StopSounds()
    {
        ++_soundRequest;
        foreach (var clip in _clips.Values) GameAudio.Mixer.Stop(clip);
    }

    private void PlayFrameSounds(string move, int frame)
    {
        if (Document.Moves.Element(move) is not { } target) return;
        foreach (var interval in target.Elements("Interval"))
        {
            if (frame < Number(interval, "Start") || frame > Number(interval, "End")) continue;
            Play(interval);
            if (interval.Attribute("Groups") is not { } groups) continue;
            foreach (var name in groups.Value.Split('|'))
                if (Document.Root.Element("EventGroups")?.Elements("EventGroup")
                    .FirstOrDefault(x => (string?)x.Attribute("Name") == name) is { } group)
                    Play(group);
        }

        void Play(XElement parent)
        {
            foreach (var evt in parent.Elements("OnFrame"))
            {
                if (Number(evt, "Frame") != frame) continue;
                foreach (var sound in evt.Elements("Sound"))
                {
                    var names = SoundNames(sound);
                    if (names.Length > 0) _ = PreviewSoundAsync(names[Random.Shared.Next(names.Length)]);
                }
            }
        }
    }

    // A slow redraw can cross several frames. Only fire cues when entering a new source frame.
    private void PlayThrough(int end)
    {
        var replay = Prediction;
        int length = replay?.Count ?? Last + 1 - First;
        for (int t = Math.Max(_soundTick, end - length + 1); t <= end; ++t)
        {
            int tick = t % length;
            if (replay == null) PlayFrameSounds(Move!.Name.LocalName, First + tick);
            else if (t == _startTick || tick == 0 || replay.SourceFrameAt(tick) != replay.SourceFrameAt(tick - 1)
                     || replay.NameAt(tick) != replay.NameAt(tick - 1))
                PlayFrameSounds(replay.NameAt(tick), replay.SourceFrameAt(tick));
        }
        _soundTick = end + 1;
    }
}
