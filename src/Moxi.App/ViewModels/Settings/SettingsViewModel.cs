using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Moxi.App.Services;
using Moxi.Core.Behavior;
using Moxi.Core.Configuration;
using Moxi.Core.Platform;
using Moxi.Core.Shortcuts;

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
        ClipboardViewModel? clipboardViewModel = null,
        IStartupService? startupService = null,
        IPlatformWindowService? windowService = null,
        IShortcutRegistrationService? shortcutRegistrationService = null,
        DataManagementService? dataManagementService = null)
    {
        General = new GeneralSettingsViewModel(settingsService, debounceDelay, uiDispatch);
        Appearance = new AppearanceSettingsViewModel(settingsService, debounceDelay, uiDispatch);
        Widgets = new WidgetsSettingsViewModel(settingsService, uiDispatch, clipboardViewModel);
        Behavior = startupService is not null && windowService is not null
            ? new BehaviorSettingsViewModel(settingsService, startupService, windowService, uiDispatch)
            : null;
        Shortcuts = new ShortcutsSettingsViewModel(settingsService, shortcutRegistrationService, uiDispatch);
        Privacy = dataManagementService is not null && clipboardViewModel is not null
            ? new PrivacySettingsViewModel(
                dataManagementService,
                clipboardViewModel,
                uiDispatch,
                () =>
                {
                    General.DiscardPendingChanges();
                    Appearance.DiscardPendingChanges();
                    Widgets.DiscardPendingChanges();
                })
            : null;
        About = new AboutSettingsViewModel();
    }

    public GeneralSettingsViewModel General { get; }

    public AppearanceSettingsViewModel Appearance { get; }

    public WidgetsSettingsViewModel Widgets { get; }

    public BehaviorSettingsViewModel? Behavior { get; }

    public ShortcutsSettingsViewModel Shortcuts { get; }

    public PrivacySettingsViewModel? Privacy { get; }

    public AboutSettingsViewModel About { get; }

    public bool HasPendingChanges =>
        General.HasPendingChanges
        || Appearance.HasPendingChanges
        || Widgets.HasPendingChanges
        || (Behavior?.HasPendingChanges ?? false)
        || Shortcuts.HasPendingChanges
        || (Privacy?.HasUnresolvedReconciliation ?? false);

    public bool HasSaveError =>
        General.HasSaveError
        || Appearance.HasSaveError
        || Widgets.HasSaveError
        || (Behavior?.HasSaveError ?? false)
        || Shortcuts.HasSaveError
        || (Privacy?.HasUnresolvedReconciliation ?? false);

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

    public bool IsBehaviorSelected
    {
        get => SelectedSection == SettingsSectionId.Behavior;
        set
        {
            if (value)
            {
                SelectedSection = SettingsSectionId.Behavior;
            }
        }
    }

    public bool IsShortcutsSelected
    {
        get => SelectedSection == SettingsSectionId.Shortcuts;
        set
        {
            if (value)
            {
                SelectedSection = SettingsSectionId.Shortcuts;
            }
        }
    }

    public bool IsPrivacySelected
    {
        get => SelectedSection == SettingsSectionId.Privacy;
        set
        {
            if (value)
            {
                SelectedSection = SettingsSectionId.Privacy;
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
        Shortcuts.CancelRecording();
        OnPropertyChanged(nameof(IsGeneralSelected));
        OnPropertyChanged(nameof(IsAppearanceSelected));
        OnPropertyChanged(nameof(IsWidgetsSelected));
        OnPropertyChanged(nameof(IsBehaviorSelected));
        OnPropertyChanged(nameof(IsShortcutsSelected));
        OnPropertyChanged(nameof(IsPrivacySelected));
        OnPropertyChanged(nameof(IsAboutSelected));
        if (value == SettingsSectionId.Privacy && Privacy is { DataCategories.Count: 0 })
        {
            _ = Privacy.RefreshOverviewAsync();
        }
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
        var behaviorOk = Behavior is null || await Behavior.FlushPendingAsync().ConfigureAwait(false);
        var shortcutsOk = await Shortcuts.FlushPendingAsync().ConfigureAwait(false);
        var privacyOk = Privacy is not { HasUnresolvedReconciliation: true }
            || (await Privacy.RetryRollbackRestorationAsync().ConfigureAwait(false)).Succeeded;
        return generalOk && appearanceOk && widgetsOk && behaviorOk && shortcutsOk && privacyOk;
    }

    public async Task<SettingsReconciliationResult> DiscardPendingChangesAsync()
    {
        General.DiscardPendingChanges();
        Appearance.DiscardPendingChanges();
        Widgets.DiscardPendingChanges();

        var errors = new List<string>();
        var behaviorResult = Behavior?.DiscardPendingChanges();
        if (behaviorResult is { Succeeded: false, ErrorMessage: not null })
        {
            errors.Add(behaviorResult.ErrorMessage);
        }

        var shortcutsResult = Shortcuts.DiscardPendingChanges();
        if (!shortcutsResult.Succeeded && shortcutsResult.ErrorMessage is not null)
        {
            errors.Add(shortcutsResult.ErrorMessage);
        }

        if (Privacy is { HasUnresolvedReconciliation: true } privacy)
        {
            var privacyResult = await privacy.RetryRollbackRestorationAsync().ConfigureAwait(false);
            if (!privacyResult.Succeeded && !string.IsNullOrWhiteSpace(privacyResult.ErrorMessage))
            {
                errors.Add(privacyResult.ErrorMessage);
            }
        }

        return errors.Count == 0
            ? SettingsReconciliationResult.Ok
            : SettingsReconciliationResult.Fail(string.Join("\n", errors));
    }

    public SettingsReconciliationResult DiscardPendingChanges()
    {
        General.DiscardPendingChanges();
        Appearance.DiscardPendingChanges();
        Widgets.DiscardPendingChanges();

        var errors = new List<string>();
        var behaviorResult = Behavior?.DiscardPendingChanges();
        if (behaviorResult is { Succeeded: false, ErrorMessage: not null })
        {
            errors.Add(behaviorResult.ErrorMessage);
        }

        var shortcutsResult = Shortcuts.DiscardPendingChanges();
        if (!shortcutsResult.Succeeded && shortcutsResult.ErrorMessage is not null)
        {
            errors.Add(shortcutsResult.ErrorMessage);
        }

        if (Privacy is { HasUnresolvedReconciliation: true } privacy)
        {
            var privacyResult = privacy.RetryRollbackRestoration();
            if (!privacyResult.Succeeded && !string.IsNullOrWhiteSpace(privacyResult.ErrorMessage))
            {
                errors.Add(privacyResult.ErrorMessage);
            }
        }

        return errors.Count == 0
            ? SettingsReconciliationResult.Ok
            : SettingsReconciliationResult.Fail(string.Join("\n", errors));
    }

    public void AcknowledgeRollbackFailure()
    {
        Behavior?.AcknowledgeRollbackFailure();
        Shortcuts.AcknowledgeRollbackFailure();
        Privacy?.AcknowledgeReconciliationFailure();
    }

    public void Dispose()
    {
        General.Dispose();
        Appearance.Dispose();
        Widgets.Dispose();
        Behavior?.Dispose();
        Shortcuts.Dispose();
        Privacy?.Dispose();
    }
}
