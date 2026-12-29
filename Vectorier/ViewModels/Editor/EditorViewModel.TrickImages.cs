using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Vectorier.Services;
using Vectorier.Services.Assets;
using Vectorier.Services.IO;
using Vectorier.Services.Projects;

namespace Vectorier.ViewModels.Editor;

public partial class EditorViewModel
{
    // The scene and Project Window often ask for the same trick at once.
    private readonly Dictionary<string, Task<Bitmap?>> _trickImages = new();
    private bool _trickImagesReleased;

    internal Task<Bitmap?> GetTrickImageAsync(string itemName)
    {
        if (_trickImagesReleased) return Task.FromResult<Bitmap?>(null);
        if (_trickImages.TryGetValue(itemName, out var cached)) return cached;
        var image = LoadTrickImageAsync(itemName);
        _trickImages.Add(itemName, image);
        return image;
    }

    private async Task<Bitmap?> LoadTrickImageAsync(string itemName)
    {
        var image = await ReadTrickImageAsync(Project, itemName);
        if (_trickImagesReleased)
        {
            image?.Dispose();
            return null;
        }
        if (image != null) InvalidateScene();
        return image;
    }

    internal static async Task<Bitmap?> ReadTrickImageAsync(ProjectInfo project, string itemName)
    {
        string folder = VPath.Combine(project.Path, "icons", "tricks");
        foreach (var ext in new[] { ".png", ".jpg", ".jpeg" })
        {
            var image = await ImageLoader.LoadAsync(AppServices.FileSystem, VPath.Combine(folder, "TRACK_" + itemName + ext));
            if (image != null) return image;
        }
        return null;
    }

    private void ReleaseTrickImages()
    {
        _trickImagesReleased = true;
        foreach (var image in _trickImages.Values)
            if (image.IsCompletedSuccessfully) image.Result?.Dispose();
        _trickImages.Clear();
    }
}
