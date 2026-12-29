using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Vectorier.Models.Scene;
using Vectorier.Services;
using Vectorier.Services.Projects;
using Vectorier.ViewModels.ProjectManager;

namespace Vectorier.ViewModels.Editor;

public sealed partial class MovesAreaViewModel(MovesEditorViewModel editor, AreaElement area) : ObservableObject
{
    [ObservableProperty] private Bitmap? _trickImage;
    private int _imageRequest;

    public bool CanResize => area.CanResize;
    public bool IsTrickArea => area.IsTrick;
    public string Layer => area.Layer;
    public int Order => area.Order;

    public string Name
    {
        get => area.Name;
        set { if (value != null && value != Name) editor.EditArea(area, a => a.Name = value); }
    }

    public double PosX
    {
        get => area.X;
        set { if (value != PosX) editor.EditArea(area, a => a.X = value); }
    }

    public double PosY
    {
        get => -area.Y;
        set { if (value != PosY) editor.EditArea(area, a => a.Y = -value); }
    }

    public double Width
    {
        get => area.Width;
        set { if (CanResize && value > 0 && value != Width) editor.EditArea(area, a => a.Width = value); }
    }

    public double Height
    {
        get => area.Height;
        set { if (CanResize && value > 0 && value != Height) editor.EditArea(area, a => a.Height = value); }
    }

    public ModeSelection Selection
    {
        get => area.Selection;
        set { if (value != Selection) editor.EditArea(area, a => a.Selection = value); }
    }

    public string AreaType
    {
        get => area.AreaType;
        set { if (value != null && value != AreaType) editor.EditArea(area, a => a.AreaType = value); }
    }

    public int Distance
    {
        get => area.Distance;
        set { if (value != Distance) editor.EditArea(area, a => a.Distance = value); }
    }

    public string ItemName
    {
        get => area.ItemName;
        set
        {
            if (value == null || value == ItemName) return;
            editor.EditArea(area, a => a.ItemName = value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(Name));
            _ = LoadImageAsync();
        }
    }

    public int AreaScore
    {
        get => area.Score;
        set { if (value != AreaScore) editor.EditArea(area, a => a.Score = value); }
    }

    public string Key
    {
        get => area.Key;
        set { if (value != null && value != Key) editor.EditArea(area, a => a.Key = value); }
    }

    public string Description
    {
        get => area.Description;
        set { if (value != null && value != Description) editor.EditArea(area, a => a.Description = value); }
    }

    internal void ReleaseImage()
    {
        ++_imageRequest;
        var old = TrickImage;
        TrickImage = null;
        old?.Dispose();
    }

    internal async Task LoadImageAsync()
    {
        ReleaseImage();
        if (!IsTrickArea || string.IsNullOrEmpty(ItemName)) return;
        int request = _imageRequest;
        var image = await EditorViewModel.ReadTrickImageAsync(editor.Project, ItemName);
        if (request == _imageRequest) TrickImage = image;
        else image?.Dispose();
    }

    [RelayCommand]
    private async Task SelectTrickAsync()
    {
        var shop = new ShopService(AppServices.FileSystem, editor.Project);
        var localization = new LocalizationService(AppServices.FileSystem, editor.Project);
        await shop.LoadAsync();
        await localization.LoadAsync();
        var tricks = TrickInfo.Load(editor.Project, shop, localization);
        await AppServices.Dialogs.ShowAsync(new TrickPickerDialogViewModel(tricks, ItemName,
            name => ItemName = name ?? string.Empty));
    }

    [RelayCommand]
    private async Task PreviewMoveAsync()
    {
        var move = editor.Document.Moves.Elements().FirstOrDefault(m =>
            string.Equals((string?)m.Attribute("ItemName"), ItemName, StringComparison.OrdinalIgnoreCase));
        if (move == null)
        {
            editor.Status = $"No move uses {ItemName}.";
            return;
        }
        var source = editor.SourcesFor(move).FirstOrDefault(s => s.Move == editor.Move &&
            (string?)s.Reaction.Attribute("AreaName") == area.Name);
        await editor.PreviewTrickAsync(move, source);
    }
}
