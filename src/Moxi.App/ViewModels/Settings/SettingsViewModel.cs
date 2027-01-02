using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Moxi.App.Services;
using Moxi.Core.Behavior;
using Moxi.Core.Configuration;
using Moxi.Core.Platform;
using Moxi.Core.Shortcuts;

namespace Moxi.App.ViewModels.Settings;

public sealed class SettingsSearchGroup
{
    public SettingsSearchGroup(SettingsSectionId section, string sectionLabel, IReadOnlyList<SettingsSearchItem> items)
    {
        Section = section;
        SectionLabel = sectionLabel;
        Items = items;
    }

    public SettingsSectionId Section { get; }

    public string SectionLabel { get; }

    public IReadOnlyList<SettingsSearchItem> Items { get; }
}

public sealed class SettingsSearchNavigationEventArgs : EventArgs
{
    public SettingsSearchNavigationEventArgs(SettingsSearchItem item)
    {
        Item = item;
    }

    public SettingsSearchItem Item { get; }
}

/// <summary>
/// Root view model for the standalone native Settings window.
/// Hosts all seven sections, metadata-driven local search, responsive navigation state,
/// and shell-level feedback aggregation.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject, IDisposable
{
    [ObservableProperty]
    private SettingsSectionId _selectedSection = SettingsSectionId.General;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private string? _highlightedSettingId;

    [ObservableProperty]
    private int _selectedSearchIndex = -1;

    [ObservableProperty]
    private bool _isCompactNavigation;

    [ObservableProperty]
    private bool _isCompactSearchOpen;

    [ObservableProperty]
    private bool _isShellFeedbackBusy;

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
                    Behavior?.DiscardPendingChanges();
                    Shortcuts.DiscardPendingChanges();
                })
            : null;
        About = new AboutSettingsViewModel();

        SubscribeFeedback(General);
        SubscribeFeedback(Appearance);
        SubscribeFeedback(Widgets);
        SubscribeFeedback(Behavior);
        SubscribeFeedback(Shortcuts);
        SubscribeFeedback(Privacy);
    }

    public event EventHandler<SettingsSearchNavigationEventArgs>? SearchNavigated;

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
        || (Privacy?.HasUnresolvedReconciliation ?? false)
        || (Privacy?.HasActiveOperation ?? false);

    public bool HasSaveError =>
        General.HasSaveError
        || Appearance.HasSaveError
        || Widgets.HasSaveError
        || (Behavior?.HasSaveError ?? false)
        || Shortcuts.HasSaveError
        || (Privacy?.HasUnresolvedReconciliation ?? false);

    public bool HasShellRecoveryBanner =>
        !string.IsNullOrEmpty(GetActiveRecoveryMessage());

    public bool HasShellFeedbackBanner =>
        HasShellRecoveryBanner || HasSaveError;

    public bool IsShellFeedbackWarning =>
        HasShellRecoveryBanner && !HasSaveError;

    public bool IsShellFeedbackError =>
        HasSaveError;

    public string ShellFeedbackMessage
    {
        get
        {
            var messages = new List<string>(4);
            if (Privacy is { HasUnresolvedReconciliation: true } privacy)
            {
                var msg = string.IsNullOrWhiteSpace(privacy.ReconciliationErrorMessage)
                    ? "Preferences reset reconciliation is unresolved."
                    : privacy.ReconciliationErrorMessage;
                AddDistinctMessage(messages, msg);
            }

            AddDistinctMessage(messages, General.SaveError);
            AddDistinctMessage(messages, Appearance.SaveError);
            AddDistinctMessage(messages, Widgets.SaveError);
            AddDistinctMessage(messages, Behavior?.SaveError);
            AddDistinctMessage(messages, Shortcuts.SaveError);

            var recovery = GetActiveRecoveryMessage();
            if (!string.IsNullOrWhiteSpace(recovery))
            {
                AddDistinctMessage(messages, recovery);
            }

            return messages.Count == 0 ? string.Empty : string.Join("\n", messages);
        }
    }

    public bool HasAnyUnresolvedRollback =>
        (Behavior?.HasUnresolvedRollback ?? false)
        || Shortcuts.HasUnresolvedRollback
        || (Privacy?.HasUnresolvedReconciliation ?? false);

    public bool CanRetryShellFeedback => HasShellFeedbackBanner && !IsShellFeedbackBusy;

    public bool CanDiscardShellFeedback => HasSaveError && HasPendingChanges && !IsShellFeedbackBusy;

    public bool CanAcknowledgeShellFeedback => HasAnyUnresolvedRollback && !IsShellFeedbackBusy;

    public ObservableCollection<SettingsSearchItem> SearchResults { get; } = [];

    public ObservableCollection<SettingsSearchGroup> GroupedSearchResults { get; } = [];

    public SettingsSearchItem? SelectedSearchResult =>
        SelectedSearchIndex >= 0 && SelectedSearchIndex < SearchResults.Count
            ? SearchResults[SelectedSearchIndex]
            : null;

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

    public bool IsCompactSearchBarVisible => IsCompactNavigation && (IsCompactSearchOpen || IsSearching);

    public bool IsExpandedSidebarVisible => !IsCompactNavigation;

    partial void OnSelectedSectionChanged(SettingsSectionId value)
    {
        Shortcuts.CancelRecording();
        Privacy?.CancelPendingConfirmationCommand.Execute(null);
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
        if (!string.IsNullOrWhiteSpace(value))
        {
            Privacy?.CancelPendingConfirmationCommand.Execute(null);
        }

        SearchResults.Clear();
        GroupedSearchResults.Clear();

        var matches = SettingsSearchCatalog.Search(value);
        if (matches.Count > 0)
        {
            // Group by section in order of first appearance (highest-scoring match),
            // then derive SearchResults directly from GroupedSearchResults so keyboard
            // navigation always matches the exact rendered top-to-bottom row order.
            var seenSections = new List<SettingsSectionId>(7);
            var bySection = new Dictionary<SettingsSectionId, List<SettingsSearchItem>>(7);
            for (var i = 0; i < matches.Count; i++)
            {
                var match = matches[i];
                if (!bySection.TryGetValue(match.Section, out var list))
                {
                    list = new List<SettingsSearchItem>(4);
                    bySection[match.Section] = list;
                    seenSections.Add(match.Section);
                }

                list.Add(match);
            }

            for (var s = 0; s < seenSections.Count; s++)
            {
                var section = seenSections[s];
                var groupItems = bySection[section];
                GroupedSearchResults.Add(new SettingsSearchGroup(
                    section,
                    SettingsSearchCatalog.GetSectionLabel(section),
                    groupItems));

                for (var j = 0; j < groupItems.Count; j++)
                {
                    SearchResults.Add(groupItems[j]);
                }
            }
        }

        SelectedSearchIndex = SearchResults.Count > 0 ? 0 : -1;

        OnPropertyChanged(nameof(IsSearching));
        OnPropertyChanged(nameof(HasSearchResults));
        OnPropertyChanged(nameof(HasNoSearchResults));
        OnPropertyChanged(nameof(IsCompactSearchBarVisible));
        OnPropertyChanged(nameof(SelectedSearchResult));
    }

    partial void OnSelectedSearchIndexChanged(int value)
    {
        OnPropertyChanged(nameof(SelectedSearchResult));
    }

    partial void OnIsCompactNavigationChanged(bool value)
    {
        if (!value)
        {
            IsCompactSearchOpen = false;
        }

        OnPropertyChanged(nameof(IsExpandedSidebarVisible));
        OnPropertyChanged(nameof(IsCompactSearchBarVisible));
    }

    partial void OnIsCompactSearchOpenChanged(bool value)
    {
        OnPropertyChanged(nameof(IsCompactSearchBarVisible));
    }

    public void MoveSearchSelection(int delta)
    {
        if (SearchResults.Count == 0)
        {
            SelectedSearchIndex = -1;
            return;
        }

        if (SelectedSearchIndex < 0)
        {
            SelectedSearchIndex = 0;
            return;
        }

        SelectedSearchIndex = Math.Clamp(SelectedSearchIndex + delta, 0, SearchResults.Count - 1);
    }

    public void OpenSelectedSearchResult()
    {
        if (SelectedSearchResult is { } selected)
        {
            OpenSearchResult(selected);
        }
        else
        {
            SelectFirstSearchResult();
        }
    }

    [RelayCommand]
    private void ClearSearch()
    {
        SearchText = string.Empty;
        IsCompactSearchOpen = false;
    }

    [RelayCommand]
    private void ToggleCompactSearch()
    {
        IsCompactSearchOpen = !IsCompactSearchOpen;
    }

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
        IsCompactSearchOpen = false;
        SearchNavigated?.Invoke(this, new SettingsSearchNavigationEventArgs(item));
    }

    public void SelectFirstSearchResult()
    {
        if (SearchResults.Count > 0)
        {
            OpenSearchResult(SearchResults[0]);
        }
    }

    [RelayCommand(CanExecute = nameof(CanRetryShellFeedback))]
    private async Task RetryShellFeedbackAsync()
    {
        if (IsShellFeedbackBusy)
        {
            return;
        }

        IsShellFeedbackBusy = true;
        RaiseFeedbackPropertiesChanged();
        try
        {
            if (HasShellRecoveryBanner)
            {
                await General.RetryLoadCommand.ExecuteAsync(null).ConfigureAwait(false);
            }

            if (HasSaveError)
            {
                _ = await FlushPendingAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            IsShellFeedbackBusy = false;
            RaiseFeedbackPropertiesChanged();
        }
    }

    [RelayCommand(CanExecute = nameof(CanDiscardShellFeedback))]
    private async Task DiscardShellFeedbackAsync()
    {
        if (IsShellFeedbackBusy)
        {
            return;
        }

        IsShellFeedbackBusy = true;
        RaiseFeedbackPropertiesChanged();
        try
        {
            _ = await DiscardPendingChangesAsync().ConfigureAwait(false);
        }
        finally
        {
            IsShellFeedbackBusy = false;
            RaiseFeedbackPropertiesChanged();
        }
    }

    [RelayCommand(CanExecute = nameof(CanAcknowledgeShellFeedback))]
    private void AcknowledgeShellFeedback()
    {
        // Acknowledge one unresolved rollback issue at a time so acknowledging one
        // cannot silently suppress another unrelated unresolved issue.
        if (Privacy is { HasUnresolvedReconciliation: true })
        {
            Privacy.AcknowledgeReconciliationFailure();
        }
        else if (Shortcuts.HasUnresolvedRollback)
        {
            Shortcuts.AcknowledgeRollbackFailure();
        }
        else if (Behavior is { HasUnresolvedRollback: true })
        {
            Behavior.AcknowledgeRollbackFailure();
        }

        RaiseFeedbackPropertiesChanged();
    }

    public async Task<bool> FlushPendingAsync()
    {
        var generalOk = await General.FlushPendingAsync().ConfigureAwait(false);
        var appearanceOk = await Appearance.FlushPendingAsync().ConfigureAwait(false);
        var widgetsOk = await Widgets.FlushPendingAsync().ConfigureAwait(false);
        var behaviorOk = Behavior is null || await Behavior.FlushPendingAsync().ConfigureAwait(false);
        var shortcutsOk = await Shortcuts.FlushPendingAsync().ConfigureAwait(false);
        if (Privacy is not null)
        {
            await Privacy.WaitForPendingOperationAsync().ConfigureAwait(false);
        }

        var privacyOk = Privacy is not { HasUnresolvedReconciliation: true }
            || (await Privacy.RetryRollbackRestorationAsync().ConfigureAwait(false)).Succeeded;
        RaiseFeedbackPropertiesChanged();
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

        RaiseFeedbackPropertiesChanged();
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
            var msg = string.IsNullOrWhiteSpace(privacy.ReconciliationErrorMessage)
                ? "Preferences reset reconciliation is unresolved."
                : privacy.ReconciliationErrorMessage;
            errors.Add(msg);
        }

        RaiseFeedbackPropertiesChanged();
        return errors.Count == 0
            ? SettingsReconciliationResult.Ok
            : SettingsReconciliationResult.Fail(string.Join("\n", errors));
    }

    public void AcknowledgeRollbackFailure()
    {
        Behavior?.AcknowledgeRollbackFailure();
        Shortcuts.AcknowledgeRollbackFailure();
        Privacy?.AcknowledgeReconciliationFailure();
        RaiseFeedbackPropertiesChanged();
    }

    public void Dispose()
    {
        UnsubscribeFeedback(General);
        UnsubscribeFeedback(Appearance);
        UnsubscribeFeedback(Widgets);
        UnsubscribeFeedback(Behavior);
        UnsubscribeFeedback(Shortcuts);
        UnsubscribeFeedback(Privacy);

        General.Dispose();
        Appearance.Dispose();
        Widgets.Dispose();
        Behavior?.Dispose();
        Shortcuts.Dispose();
        Privacy?.Dispose();
    }

    private void SubscribeFeedback(INotifyPropertyChanged? section)
    {
        if (section is not null)
        {
            section.PropertyChanged += OnSectionFeedbackPropertyChanged;
        }
    }

    private void UnsubscribeFeedback(INotifyPropertyChanged? section)
    {
        if (section is not null)
        {
            section.PropertyChanged -= OnSectionFeedbackPropertyChanged;
        }
    }

    private void OnSectionFeedbackPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(GeneralSettingsViewModel.HasSaveError)
            or nameof(GeneralSettingsViewModel.SaveError)
            or nameof(GeneralSettingsViewModel.HasRecoveryBanner)
            or nameof(GeneralSettingsViewModel.RecoveryMessage)
            or nameof(GeneralSettingsViewModel.HasPendingChanges)
            or nameof(BehaviorSettingsViewModel.HasUnresolvedRollback)
            or nameof(PrivacySettingsViewModel.HasUnresolvedReconciliation)
            or nameof(PrivacySettingsViewModel.ReconciliationErrorMessage))
        {
            RaiseFeedbackPropertiesChanged();
        }
    }

    private void RaiseFeedbackPropertiesChanged()
    {
        OnPropertyChanged(nameof(HasPendingChanges));
        OnPropertyChanged(nameof(HasSaveError));
        OnPropertyChanged(nameof(HasShellRecoveryBanner));
        OnPropertyChanged(nameof(HasShellFeedbackBanner));
        OnPropertyChanged(nameof(IsShellFeedbackWarning));
        OnPropertyChanged(nameof(IsShellFeedbackError));
        OnPropertyChanged(nameof(ShellFeedbackMessage));
        OnPropertyChanged(nameof(HasAnyUnresolvedRollback));
        OnPropertyChanged(nameof(CanRetryShellFeedback));
        OnPropertyChanged(nameof(CanDiscardShellFeedback));
        OnPropertyChanged(nameof(CanAcknowledgeShellFeedback));
        RetryShellFeedbackCommand.NotifyCanExecuteChanged();
        DiscardShellFeedbackCommand.NotifyCanExecuteChanged();
        AcknowledgeShellFeedbackCommand.NotifyCanExecuteChanged();
    }

    private static void AddDistinctMessage(List<string> messages, string? message)
    {
        if (!string.IsNullOrWhiteSpace(message) && !messages.Contains(message, StringComparer.Ordinal))
        {
            messages.Add(message);
        }
    }

    private string? GetActiveRecoveryMessage()
    {
        if (General.HasRecoveryBanner)
        {
            return General.RecoveryMessage;
        }

        if (Appearance.HasRecoveryBanner)
        {
            return Appearance.RecoveryMessage;
        }

        if (Widgets.HasRecoveryBanner)
        {
            return Widgets.RecoveryMessage;
        }

        if (Behavior is { HasRecoveryBanner: true })
        {
            return Behavior.RecoveryMessage;
        }

        if (Shortcuts.HasRecoveryBanner)
        {
            return Shortcuts.RecoveryMessage;
        }

        return null;
    }

    private string? GetFirstSaveErrorMessage()
    {
        if (General.HasSaveError)
        {
            return General.SaveError;
        }

        if (Appearance.HasSaveError)
        {
            return Appearance.SaveError;
        }

        if (Widgets.HasSaveError)
        {
            return Widgets.SaveError;
        }

        if (Behavior is { HasSaveError: true })
        {
            return Behavior.SaveError;
        }

        if (Shortcuts.HasSaveError)
        {
            return Shortcuts.SaveError;
        }

        return null;
    }
}
