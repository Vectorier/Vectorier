using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Xml.Linq;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.Input;
using Vectorier.Models.Scene;
using Vectorier.Services;
using Vectorier.Services.Collab;
using Vectorier.Services.Game;
using Vectorier.Services.IO;
using Vectorier.Services.Localization;
using Vectorier.Services.Xml;
using Vectorier.ViewModels.ProjectManager;

namespace Vectorier.ViewModels.Editor;

public partial class EditorViewModel
{
    /// <summary>Asks to save unsaved changes. Returns false when the user cancelled.</summary>
    private async Task<bool> ConfirmDiscardAsync()
    {
        if (!await Dynamics.TryExitAsync())
            return false;
        CommitPending();
        if (!IsDirty)
            return true;
        var choice = IsGuestLevel ? await AskSaveCopyAsync()
            : await AppServices.Dialogs.AskSaveChangesAsync(Document.LevelName + ".xml");
        return choice switch
        {
            SaveChoice.Save when IsGuestLevel => await SaveAsAsync() && !IsDirty,
            SaveChoice.Save => await SaveAsync() && !IsDirty,
            SaveChoice.DontSave => true,
            _ => false,
        };
    }

    [RelayCommand]
    private async Task NewLevel()
    {
        if (!await ConfirmLeaveCollabAsync() || !await ConfirmDiscardAsync())
            return;
        var doc = new SceneDocument { LevelName = NewLevelName };
        await ResolveDefinitionsAsync(doc.Settings);
        SetDocument(doc, null);
        StatusText = Loc.T("New level");
    }

    [RelayCommand]
    private async Task Open()
    {
        var topLevel = AppServices.Shell.CurrentTopLevel;
        if (topLevel == null)
            return;
        if (!await ConfirmLeaveCollabAsync() || !await ConfirmDiscardAsync())
            return;

        var start = await AppServices.FileSystem.GetStorageFolderAsync(Project.LevelsFolder, topLevel.StorageProvider);
        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Loc.T("Open Level"),
            AllowMultiple = false,
            SuggestedStartLocation = start,
            FileTypeFilter = new[] { new FilePickerFileType(Loc.T("Vector Level XML")) { Patterns = new[] { "*.xml" } } },
        });
        var file = files.FirstOrDefault();
        if (file == null)
            return;

        try
        {
            IsLoading = true;
            string name = VPath.GetFileNameWithoutExtension(file.Name);
            string? relative = file.TryGetLocalPath() is { } local ? AppServices.FileSystem.TryGetRelativePath(local) : null;
            if (relative != null)
            {
                await LoadFromPathAsync(relative, name);
            }
            else
            {
                byte[] data;
                await using (var stream = await file.OpenReadAsync())
                using (var memory = new MemoryStream())
                {
                    await stream.CopyToAsync(memory);
                    data = memory.ToArray();
                }
                var doc = await LoadDocumentAsync(data, name);
                doc.ExternalFile = file;
                SetDocument(doc, null);
            }
        }
        catch (Exception ex)
        {
            await AppServices.Dialogs.ShowMessageAsync(Loc.T("Open Level"), Loc.T("The level could not be opened:\n") + ex.Message, MessageKind.Error);
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    private Task<bool> Save() => SaveAsync();

    public async Task<bool> SaveAsync()
    {
        if (IsGuestLevel)
        {
            await ExplainOwnerSaveAsync();
            return false;
        }
        CommitPending();
        if (ObjectEdit != null)
            return await SaveObjectAsync();
        bool saved = !Document.HasLocation ? await SaveAsAsync() : await WriteDocumentAsync(Document.FilePath, Document.ExternalFile, Document.LevelName);
        if (saved)
            Services.Tutorial.TutorialSignals.Saves++;
        return saved;
    }

    [RelayCommand]
    private Task<bool> SaveAs() => SaveAsAsync();

    private static readonly Regex InvalidLevelChars = new("[^A-Za-z0-9_]", RegexOptions.Compiled);

    /// <summary>Level file names use Vector's convention: upper case, words joined with underscores.</summary>
    public static string NormalizeLevelName(string name)
    {
        name = InvalidLevelChars.Replace(name.Trim().Replace(' ', '_'), "_");
        while (name.Contains("__", StringComparison.Ordinal))
            name = name.Replace("__", "_");
        name = name.Trim('_').ToUpperInvariant();
        return string.IsNullOrEmpty(name) ? NewLevelName.ToUpperInvariant() : name;
    }

    public async Task<bool> SaveAsAsync()
    {
        var topLevel = AppServices.Shell.CurrentTopLevel;
        if (topLevel == null)
            return false;
        CommitPending();

        var original = Document;
        bool wasShared = Collab.Editor == this;
        bool guest = IsGuestLevel;
        string suggested = (Document.LevelName == NewLevelName ? NewLevelName : NormalizeLevelName(Document.LevelName)) + ".xml";
        var start = guest ? null : await AppServices.FileSystem.GetStorageFolderAsync(Project.LevelsFolder, topLevel.StorageProvider);
        var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = guest ? Loc.T("Save a Local Copy") : Loc.T("Save Level As"),
            SuggestedFileName = suggested,
            SuggestedStartLocation = start,
            DefaultExtension = "xml",
            ShowOverwritePrompt = true,
            FileTypeChoices = new[] { new FilePickerFileType(Loc.T("Vector Level XML")) { Patterns = new[] { "*.xml" } } },
        });
        if (file == null)
            return false;

        string chosen = VPath.GetFileNameWithoutExtension(file.Name);
        string normalized = NormalizeLevelName(chosen);
        string? relative = file.TryGetLocalPath() is { } local ? AppServices.FileSystem.TryGetRelativePath(local) : null;

        bool shared = Collab.Editor == this;
        if (guest && relative != null && (string.Equals(relative, Document.FilePath, StringComparison.OrdinalIgnoreCase)
            || shared && relative.StartsWith(Project.Path + "/", StringComparison.OrdinalIgnoreCase)))
        {
            await AppServices.Dialogs.ShowMessageAsync(Loc.T("Save a Local Copy"),
                Loc.T("Choose a location outside the shared project so your copy stays on this computer."));
            return false;
        }
        if (relative != null && !shared && !guest)
        {
            string target = VPath.Combine(VPath.GetDirectory(relative), normalized + ".xml");
            if (!string.Equals(target, relative, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
                && await AppServices.FileSystem.FileExistsAsync(target)
                && !await AppServices.Dialogs.ConfirmAsync(Loc.T("Save Level As"),
                    Loc.F("'{0}' already exists. Replace it?", target), Loc.T("Save"), Loc.T("Cancel"), MessageKind.Warning))
                return false;
            relative = target;
            chosen = normalized;
        }

        if (Document != original || shared != wasShared)
            return false;

        // The session watches one fixed level path. Save As elsewhere makes a copy.
        bool copy = shared && !string.Equals(relative, Document.FilePath,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        return await WriteDocumentAsync(relative, relative == null ? file : null, chosen, saveAs: !shared, copy: copy);
    }

    private SceneXmlWriter CreateWriter() => new()
    {
        TextureSizeProvider = name => Context.Textures.TryGetSize(name),
    };

    /// <summary>Serializes the scene to XML bytes. Errors are reported in <paramref name="errors"/>.</summary>
    public byte[] ExportXml(out List<string> errors)
    {
        // Elements previewed by the Dynamic Editor are written at their rest pose.
        using (Dynamics.SuspendPreview())
        {
            // The file needs the computed sets. Saving shouldn't broadcast a settings edit.
            var (city, ground) = ComputeAutoSets(Document);
            var writer = CreateWriter();
            var xml = writer.WriteLevel(Document, city, ground);
            errors = writer.Errors;
            return XmlHelpers.ToBytes(xml);
        }
    }

    private readonly System.Threading.SemaphoreSlim _levelWrites = new(1, 1);

    internal bool IsSavingLevel => SaveAsCommand.IsRunning || SaveCommand.IsRunning || _levelWrites.CurrentCount == 0;

    private async Task<bool> WriteDocumentAsync(string? path, IStorageFile? external, string name, bool saveAs = false, bool copy = false)
    {
        try
        {
            var document = Document;
            if (await WriteLevelAsync(path, external, name, saveAs, copy) == null)
                return false;
            if (Document == document)
                StatusText = Loc.F("Saved {0}.xml", name);
            return true;
        }
        catch (Exception ex)
        {
            await AppServices.Dialogs.ShowMessageAsync(Loc.T("Save"), Loc.T("The level could not be saved:\n") + ex.Message, MessageKind.Error);
            return false;
        }
    }

    private sealed record LevelSave(SavePoint Point, byte[] Data, List<(string, Dictionary<string, string>)> Triggers,
        List<Services.Projects.StoredSurface> Surfaces);

    private sealed class PendingWrite(LevelSave save, string? path, IStorageFile? external, string name)
    {
        public LevelSave Save = save;
        public readonly string? Path = path;
        public readonly IStorageFile? External = external;
        public readonly string Name = name;
        public Task<byte[]?>? Work;
    }

    private PendingWrite? _nextWrite;

    private Task<byte[]?> WriteLevelAsync(string? path, IStorageFile? external, string name, bool saveAs = false,
        bool copy = false, bool play = false)
    {
        var point = BeginSave();
        if (Collab.Editor == this && Collab.LevelSync is { } sync && sync.WaitForHost?.Invoke() != true)
            sync.Flush(includeSettings: true);

        // Capture everything at the click, even if another save is still writing.
        bool regular = !saveAs && !copy && !play;
        var pending = regular ? _nextWrite : null;
        if (pending != null && (pending.Path != path || pending.External != external || pending.Save.Point.Document != Document))
            pending = null;
        if (pending?.Save.Point == point && pending.Work != null)
            return pending.Work;

        byte[] data = ExportXml(out var errors);
        if (errors.Count > 0)
            throw new InvalidDataException(string.Join("\n", errors));
        var triggers = Document.AllElements().OfType<TriggerElement>()
            .Where(t => t.VariableTypes.Count > 0)
            .Select(t => (t.TypeCacheKey, new Dictionary<string, string>(t.VariableTypes))).ToList();
        var save = new LevelSave(point, data, triggers, CaptureSurfaces());

        // Keep just the latest Ctrl+S behind the write in progress.
        if (pending?.Work != null)
        {
            pending.Save = save;
            return pending.Work;
        }

        var request = new PendingWrite(save, path, external, name);
        _nextWrite = regular ? request : null;
        return request.Work = WriteCapturedLevelAsync(request, saveAs, copy);
    }

    private async Task<byte[]?> WriteCapturedLevelAsync(PendingWrite request, bool saveAs, bool copy)
    {
        await _levelWrites.WaitAsync();
        try
        {
            if (_nextWrite == request)
                _nextWrite = null;
            var save = request.Save;
            var document = save.Point.Document;
            if (Document != document || (saveAs && Collab.Editor == this))
                return null;
            if (IsGuestLevel && ((!copy && !saveAs) || (request.Path != null &&
                string.Equals(request.Path, document.FilePath, StringComparison.OrdinalIgnoreCase))))
                return null;

            var path = request.Path;
            var external = request.External;
            if (path != null)
                await AppServices.FileSystem.WriteAllBytesAsync(path, save.Data);
            else if (external?.TryGetLocalPath() is { } local && AppServices.FileSystem is NativeFileSystem native)
                await native.WritePickedFileAsync(local, save.Data);
            else if (external != null)
            {
                await using var stream = await external.OpenWriteAsync();
                stream.SetLength(0);
                await stream.WriteAsync(save.Data);
            }
            else
                return null;

            if (saveAs && Document == document && Collab.Editor != this)
            {
                document.IsGuestLevel = false;
                document.FilePath = path;
                document.ExternalFile = external;
                document.LevelName = request.Name;
                OnPropertyChanged(nameof(Title));
                Hierarchy.Rebuild();
            }

            string key = path ?? request.Name;
            Context.EditorCache.SetLevelTriggerTypes(key, save.Triggers);
            StoreSurfaces(key, save.Surfaces);
            await Context.EditorCache.SaveAsync();
            if (!copy && document.FilePath == path && document.ExternalFile == external)
                MarkSaved(save.Point);
            return save.Data;
        }
        finally
        {
            _levelWrites.Release();
        }
    }

    private Task<byte[]?> SaveForPlayAsync(string name)
    {
        if (IsGuestLevel || Document.ExternalFile != null)
        {
            // Never play a copy over a project level with the same name.
            byte[] data = ExportXml(out var errors);
            if (errors.Count > 0)
                throw new InvalidDataException(string.Join("\n", errors));
            return Task.FromResult<byte[]?>(data);
        }
        string target = Document.FilePath ?? VPath.Combine(Project.LevelsFolder, name + ".xml");
        return WriteLevelAsync(target, null, name, play: true);
    }

    [RelayCommand(CanExecute = nameof(CanPlay))]
    private Task PlayLevel() => PlayAsync(false);

    [RelayCommand(CanExecute = nameof(CanPlay))]
    private Task PlayLevelHunter() => PlayAsync(true);

    private async Task PlayAsync(bool hunter)
    {
        CommitPending();
        try
        {
            // Saved first, as before: the played level is the level on disk.
            string levelName = Document.LevelName;
            bool empty = !Document.AllElements().Any();
            byte[]? data = await SaveForPlayAsync(levelName);
            if (data == null)
                return;

            // An empty level gets a spawn for this run only (the file keeps the level as it is).
            byte[] run = data;
            if (empty)
            {
                XDocument xml;
                using (var stream = new MemoryStream(data))
                    xml = XDocument.Load(stream);
                PlayHereXml.AddDefaultSpawn(xml);
                run = XmlHelpers.ToBytes(xml);
            }

            if (await StartGameAsync(levelName, run, hunter, Loc.T("Play Level")))
                StatusText = hunter ? Loc.F("Playing {0} in Hunter Mode", levelName) : Loc.F("Playing {0}", levelName);
        }
        catch (Exception ex)
        {
            await AppServices.Dialogs.ShowMessageAsync(Loc.T("Play Level"), ex.Message, MessageKind.Error);
        }
    }

    [RelayCommand]
    private async Task OpenLevelSettings()
    {
        CommitPending();
        var dialog = new LevelSettingsViewModel(this, Document.Settings.Clone());
        if (await AppServices.Dialogs.ShowAsync(dialog) is not LevelSettings result)
            return;
        await ApplySettingsAsync(result);
    }

    public async Task ApplySettingsAsync(LevelSettings settings)
    {
        bool setsChanged = !settings.CitySets.SequenceEqual(Document.Settings.CitySets) ||
                           !settings.GroundSets.SequenceEqual(Document.Settings.GroundSets);
        Document.Settings = settings;
        if (setsChanged)
        {
            Context.Objects.Invalidate();
            await ResolveDefinitionsAsync(settings);
            ResolveReferences();
            RaiseStructureChanged();
        }
        MarkChanged();
        CommitPending();
    }

    [RelayCommand]
    private async Task OpenPreferences()
    {
        await AppServices.Dialogs.ShowAsync(new PreferencesViewModel());
        SceneInvalidated?.Invoke();
    }

    [RelayCommand]
    private async Task Quit()
    {
        if (!await ConfirmLeaveCollabAsync() || !await ConfirmDiscardAsync())
            return;
        _closingConfirmed = true;
        string? select = Document.FilePath != null ? Document.LevelName : null;
        AppServices.Shell.Show(new ProjectManagerViewModel(Project, "Levels", select));
    }

    private bool _closingConfirmed;

    public async Task<bool> CanCloseAsync()
    {
        if (_closingConfirmed)
            return true;
        return await ConfirmLeaveCollabAsync() && await ConfirmDiscardAsync();
    }

    /// <summary>The session ended from the host's side: this editor closes without asking anything more.</summary>
    internal void CloseForCollabEnd(bool confirmed = true) => _closingConfirmed = confirmed;

    public void OnClosed()
    {
        CollabSession.Current.EditorClosed(this);
        MoveVisualizer.Stop();
        Dynamics.StopPreview();
        UnhookGame();
        Paint.Reset();
        // This level's textures go (the next screen loads only what it draws: it has drawn nothing yet).
        Context.Textures.ReleaseLoaded();
        ReleaseTrickImages();
        Controls.Scene.TintCache.Clear();
        // The parsed object files and the game's data go too, unless the screen after this one is an editor of
        // the same project, which uses them.
        if (AppServices.Shell.CurrentScreen is EditorViewModel next && !ReferenceEquals(next, this)
            && string.Equals(next.Project.Path, Project.Path, StringComparison.Ordinal))
            return;
        GameHost.Current.ReleaseProjectData();
        ProjectContext.ReleaseEditorData(Project);
    }
}
