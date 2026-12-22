using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Moxi.Core.Configuration;

namespace Moxi.App.ViewModels.Settings;

/// <summary>
/// Root view model for the standalone native Settings window.
/// Hosts only implemented sections (General, About) and metadata-driven local search.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject, IDisposable
{
    [ObservableProperty]
    private SettingsSectionId _selectedSection = SettingsSectionId.General;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private string? _highlightedSettingId;

    public SettingsViewModel(
        MoxiSettingsService settingsService,
        TimeSpan? debounceDelay = null,
        Action<Action>? uiDispatch = null,
        ClipboardViewModel? clipboardViewModel = null)
    {
        General = new GeneralSettingsViewModel(settingsService, debounceDelay, uiDispatch);
        Appearance = new AppearanceSettingsViewModel(settingsService, debounceDelay, uiDispatch);
        Widgets = new WidgetsSettingsViewModel(settingsService, uiDispatch, clipboardViewModel);
        About = new AboutSettingsViewModel();
    }

    public GeneralSettingsViewModel General { get; }

    public AppearanceSettingsViewModel Appearance { get; }

    public WidgetsSettingsViewModel Widgets { get; }

    public AboutSettingsViewModel About { get; }

    public bool HasPendingChanges => General.HasPendingChanges || Appearance.HasPendingChanges || Widgets.HasPendingChanges;

    public bool HasSaveError => General.HasSaveError || Appearance.HasSaveError || Widgets.HasSaveError;

    public ObservableCollection<SettingsSearchItem> SearchResults { get; } = [];

    public bool IsGeneralSelected
    {
        get => SelectedSection == SettingsSectionId.General;
        set
        {
            if (value)
            {
                SelectedSection = SettingsSectionId.General;
            }
        }
    }

    public bool IsAppearanceSelected
    {
        get => SelectedSection == SettingsSectionId.Appearance;
        set
        {
            if (value)
            {
                SelectedSection = SettingsSectionId.Appearance;
            }
        }
    }

    public bool IsWidgetsSelected
    {
        get => SelectedSection == SettingsSectionId.Widgets;
        set
        {
            if (value)
            {
                SelectedSection = SettingsSectionId.Widgets;
            }
        }
    }

    public bool IsAboutSelected
    {
        get => SelectedSection == SettingsSectionId.About;
        set
        {
            if (value)
            {
                SelectedSection = SettingsSectionId.About;
            }
        }
    }

    public bool IsSearching => !string.IsNullOrWhiteSpace(SearchText);

    public bool HasSearchResults => SearchResults.Count > 0;

    public bool HasNoSearchResults => IsSearching && SearchResults.Count == 0;

    partial void OnSelectedSectionChanged(SettingsSectionId value)
    {
        OnPropertyChanged(nameof(IsGeneralSelected));
        OnPropertyChanged(nameof(IsAppearanceSelected));
        OnPropertyChanged(nameof(IsWidgetsSelected));
        OnPropertyChanged(nameof(IsAboutSelected));
    }

    partial void OnSearchTextChanged(string value)
    {
        SearchResults.Clear();
        foreach (var match in SettingsSearchCatalog.Search(value))
        {
            SearchResults.Add(match);
        }

        OnPropertyChanged(nameof(IsSearching));
        OnPropertyChanged(nameof(HasSearchResults));
        OnPropertyChanged(nameof(HasNoSearchResults));
    }

    [RelayCommand]
    private void ClearSearch() => SearchText = string.Empty;

    [RelayCommand]
    public void OpenSearchResult(SettingsSearchItem? item)
    {
        if (item is null)
        {
            return;
        }

        SelectedSection = item.Section;
        HighlightedSettingId = item.Id;
        SearchText = string.Empty;
    }

    public void SelectFirstSearchResult()
    {
        if (SearchResults.Count > 0)
        {
            OpenSearchResult(SearchResults[0]);
        }
    }

    public async Task<bool> FlushPendingAsync()
    {
        var generalOk = await General.FlushPendingAsync().ConfigureAwait(false);
        var appearanceOk = await Appearance.FlushPendingAsync().ConfigureAwait(false);
        var widgetsOk = await Widgets.FlushPendingAsync().ConfigureAwait(false);
        return generalOk && appearanceOk && widgetsOk;
    }

    public void DiscardPendingChanges()
    {
        General.DiscardPendingChanges();
        Appearance.DiscardPendingChanges();
        Widgets.DiscardPendingChanges();
    }

    public void Dispose()
    {
        General.Dispose();
        Appearance.Dispose();
        Widgets.Dispose();
    }
}
