using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Xml.Linq;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.Input;
using Vectorier.Services;
using Vectorier.Services.IO;
using Vectorier.Services.MoveVisualizer;

namespace Vectorier.ViewModels.Editor;

public sealed partial class MovesEditorViewModel
{
    private static readonly FilePickerFileType MovesXml = new("Moves XML") { Patterns = ["*.xml"] };

    private static MovesDocument EmptyMoves(XElement? config = null)
    {
        // The game still reads the camera and taser settings with an empty move list.
        var settings = config == null ? new XElement("Config") : new XElement(config);
        if (settings.Element("Taser") == null)
            settings.Add(new XElement("Taser", new XAttribute("Distance", 250), new XAttribute("Time", "0.35"), new XAttribute("HeightFactor", 2)));
        var root = new XElement("root", settings, new XElement("Sounds"), new XElement("EventGroups"),
            new XElement("ReactionGroups"), new XElement("Moves"));
        return new MovesDocument(System.Text.Encoding.UTF8.GetBytes(root.ToString()));
    }

    [RelayCommand]
    private async Task NewMoves()
    {
        if (!Ready || !await AppServices.Dialogs.ConfirmAsync("New Moves",
            "Start with empty moves and groups? Saving will replace this project’s moves.xml. Use Save As to keep a separate copy.",
            "New Moves", "Cancel", MessageKind.Warning) || !await CanCloseAsync()) return;

        ReplaceMoves(EmptyMoves(Document.Root.Element("Config")), "New moves");
    }

    private bool IsProjectFile(IStorageFile file) =>
        file.TryGetLocalPath() is { } path && string.Equals(AppServices.FileSystem.TryGetRelativePath(path), Path,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private async Task ReloadProjectAsync()
    {
        // The save prompt may have replaced the file we just picked.
        if (!await CanCloseAsync()) return;
        var bytes = await AppServices.FileSystem.ReadAllBytesAsync(Path);
        var incoming = new MovesDocument(bytes);
        incoming.Validate();
        _original = bytes;
        ReplaceMoves(incoming, "moves.xml", true);
    }

    [RelayCommand]
    private async Task OpenMoves()
    {
        if (!Ready || AppServices.Shell.CurrentTopLevel is not { } top) return;
        try
        {
            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Open Moves", FileTypeFilter = [MovesXml], AllowMultiple = false,
                SuggestedStartLocation = await AppServices.FileSystem.GetStorageFolderAsync(project.AnimationsFolder, top.StorageProvider)
            });
            if (files.FirstOrDefault() is not { } file) return;
            if (IsProjectFile(file))
            {
                await ReloadProjectAsync();
                return;
            }

            using var buffer = new MemoryStream();
            await using (var input = await file.OpenReadAsync()) await input.CopyToAsync(buffer);
            var incoming = new MovesDocument(buffer.ToArray());
            incoming.Validate();
            if (await CanCloseAsync()) ReplaceMoves(incoming, file.Name);
        }
        catch (Exception ex)
        {
            await AppServices.Dialogs.ShowMessageAsync("Open Moves", ex.Message, MessageKind.Error);
        }
    }

    private void ReplaceMoves(MovesDocument document, string name, bool reloaded = false)
    {
        Stop();
        ClearPrediction();
        if (!reloaded) document.UseSavedVersionOf(Document);
        Document = document;
        _testMove = null;
        Select(Document.Moves.Element("RunForward") ?? Document.Moves.Elements().FirstOrDefault() ?? Document.Moves);
        Status = name + "   ·   Save writes to the project’s animations/moves.xml";
    }

    [RelayCommand]
    private async Task SaveAs()
    {
        if (!Ready || AppServices.Shell.CurrentTopLevel is not { } top) return;
        CommitField?.Invoke();
        try
        {
            Document.Validate();
            var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save Moves As", DefaultExtension = "xml", SuggestedFileName = "moves-copy.xml",
                FileTypeChoices = [MovesXml], ShowOverwritePrompt = true
            });
            if (file == null) return;
            if (IsProjectFile(file))
            {
                await WriteAsync();
                return;
            }
            if (file.TryGetLocalPath() is { } local && AppServices.FileSystem is NativeFileSystem native)
                await native.WritePickedFileAsync(local, Document.Data);
            else
            {
                await using var output = await file.OpenWriteAsync();
                if (output.CanSeek) output.SetLength(0);
                await output.WriteAsync(Document.Data);
            }
            Status = $"Saved a copy to {file.Name}   ·   Save still writes to the project";
        }
        catch (Exception ex)
        {
            await AppServices.Dialogs.ShowMessageAsync("Save Moves As", ex.Message, MessageKind.Error);
        }
    }
}
