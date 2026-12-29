using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Vectorier.Services;
using Vectorier.Services.Localization;
using Vectorier.Services.Projects;
using Vectorier.ViewModels.Editor;

namespace Vectorier.ViewModels.ProjectManager;

/// <summary>Second window: manages one project's levels, locations and assets.</summary>
public sealed partial class ProjectManagerViewModel : ViewModelBase, IScreen
{
    public ProjectManagerViewModel(ProjectInfo project, string? initialPage = null, string? selectLevel = null)
    {
        Project = project;
        var fs = AppServices.FileSystem;
        LocationList = new LocationListService(fs, project);
        Localization = new LocalizationService(fs, project);
        Shop = new ShopService(fs, project);

        Levels = new LevelsPageViewModel(this);
        Locations = new LocationsPageViewModel(this);
        Pages.Add(Levels);
        Pages.Add(Locations);
        Pages.Add(new TexturesPageViewModel(this));
        Pages.Add(new AnimationsPageViewModel(this));
        Pages.Add(new TricksPageViewModel(this));
        Pages.Add(new GearsPageViewModel(this));
        Pages.Add(FileListPageViewModel.Models(this));
        Pages.Add(FileListPageViewModel.Musics(this));
        Pages.Add(FileListPageViewModel.Sounds(this));
        Pages.Add(FileListPageViewModel.Videos(this));
        Pages.Add(FileListPageViewModel.XmlFiles(this));

        _pendingLevelSelection = selectLevel;
        SelectedPage = Pages.FirstOrDefault(p => p.IconKey == initialPage) ?? Levels;
    }

    private string? _pendingLevelSelection;

    public ProjectInfo Project { get; }
    public string Title => Loc.F("Project Manager - {0}", Project.Name);
    public Size PreferredSize => new(1280, 800);
    public bool StartMaximized => false;

    public LocationListService LocationList { get; }
    public LocalizationService Localization { get; }
    public ShopService Shop { get; }

    public LevelsPageViewModel Levels { get; }
    public LocationsPageViewModel Locations { get; }

    public ObservableCollection<PmPageViewModel> Pages { get; } = new();

    [ObservableProperty] private PmPageViewModel? _selectedPage;

    private Task? _sharedLoad;

    /// <summary>Loads List_Payed.xml, localization and shop once for all pages.</summary>
    public Task EnsureSharedDataAsync()
    {
        if (_sharedLoad == null || _sharedLoad.IsFaulted || _sharedLoad.IsCanceled)
            _sharedLoad = LoadSharedAsync();
        return _sharedLoad;
    }

    private async Task LoadSharedAsync()
    {
        await LocationList.LoadAsync();
        await Localization.LoadAsync(forEditing: true);
        await Shop.LoadAsync(forEditing: true);
    }

    partial void OnSelectedPageChanged(PmPageViewModel? oldValue, PmPageViewModel? newValue) => oldValue?.OnDeactivated();

    async partial void OnSelectedPageChanged(PmPageViewModel? value)
    {
        if (value == null)
            return;
        if (!await value.EnsureLoadedAsync() || value != SelectedPage)
            return;
        if (value == Locations)
            await Locations.EnsureFreshAsync();
        if (value == Levels && _pendingLevelSelection != null)
        {
            Levels.SelectLevelByName(_pendingLevelSelection);
            _pendingLevelSelection = null;
        }
    }

    [System.Flags]
    private enum Changes { List = 1, Localization = 2, Shop = 4 }

    private Changes _dirty;
    private Task<bool>? _pendingSave;
    private string _savingFile = string.Empty;

    internal void SaveTracksSoon() => _ = QueueSave(Changes.List | Changes.Localization, delay: true);
    internal void SaveListSoon() => _ = QueueSave(Changes.List, delay: true);
    internal Task SaveShopAsync() => QueueSave(Changes.Shop | Changes.Localization);
    internal Task SaveLocalizationAsync() => QueueSave(Changes.Localization);
    internal Task SaveLevelsAsync() => QueueSave(Changes.List | Changes.Localization);

    private Task<bool> QueueSave(Changes changes, bool delay = false)
    {
        _dirty |= changes;
        if (_pendingSave == null || _pendingSave.IsCompleted)
            _pendingSave = SaveChangesAsync(delay);
        return _pendingSave;
    }

    private async Task<bool> SaveChangesAsync(bool delay)
    {
        if (delay)
            await Task.Delay(300);
        else
            await Task.Yield();

        // A field may change again while its file is being written.
        while (_dirty != 0)
        {
            Changes changes = _dirty;
            _dirty = 0;
            try
            {
                if ((changes & Changes.List) != 0)
                {
                    _savingFile = "List_Payed.xml";
                    await LocationList.SaveAsync();
                    changes &= ~Changes.List;
                }
                if ((changes & Changes.Shop) != 0)
                {
                    _savingFile = "Shop_payed.xml";
                    await Shop.SaveAsync();
                    changes &= ~Changes.Shop;
                }
                if ((changes & Changes.Localization) != 0)
                {
                    _savingFile = "localization_all.xml";
                    await Localization.SaveAsync();
                }
            }
            catch (System.Exception ex)
            {
                _dirty |= changes;
                await AppServices.Dialogs.ShowMessageAsync(Loc.T("Save"), ex.Message, MessageKind.Error);
                return false;
            }
        }
        return true;
    }

    public async Task<bool> CanCloseAsync()
    {
        while (_pendingSave is { } save)
        {
            bool saved = await save;
            if (save != _pendingSave)
                continue;
            if (saved)
                return true;

            var choice = await AppServices.Dialogs.AskSaveChangesAsync(_savingFile);
            if (choice != SaveChoice.Save)
                return choice == SaveChoice.DontSave;
            _ = QueueSave(_dirty);
        }
        return true;
    }

    public void OnClosed() => AppServices.Platform.StopSound();

    [RelayCommand]
    private async Task BackToProjects()
    {
        if (await CanCloseAsync() && AppServices.Shell.CurrentScreen == this)
            AppServices.Shell.Show(new ProjectSelectionViewModel());
    }

    /// <summary>Closes the Project Manager and opens the level in the editor.</summary>
    public async void OpenLevel(LevelData level)
    {
        if (!await CanCloseAsync() || AppServices.Shell.CurrentScreen != this)
            return;
        string path = Services.IO.VPath.Combine(Project.LevelsFolder, level.Name + ".xml");
        AppServices.Shell.Show(new EditorViewModel(Project, level.Name, path));
    }

    [RelayCommand]
    private async Task OpenMovesEditor()
    {
        if (await CanCloseAsync() && AppServices.Shell.CurrentScreen == this)
            AppServices.Shell.Show(new MovesEditorViewModel(Project));
    }

    [RelayCommand]
    private async Task OpenEmptyEditor()
    {
        if (await CanCloseAsync() && AppServices.Shell.CurrentScreen == this)
            AppServices.Shell.Show(new EditorViewModel(Project, null, null));
    }
}
