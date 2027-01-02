using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Moxi.Core.Clipboard;

namespace Moxi.App.ViewModels;

/// <summary>
/// Presentation row model for an individual in-memory clipboard history entry.
/// Updates properties in place so list refreshes do not tear down unchanged WPF item containers.
/// </summary>
public sealed partial class ClipboardEntryItem : ObservableObject
{
    public ClipboardEntryItem(
        Guid id,
        string previewText,
        string displayPreview,
        string accessibleSummary,
        string rawText,
        string relativeTime,
        bool isPinned,
        string sectionHeader = "")
    {
        Id = id;
        _previewText = previewText;
        _displayPreview = displayPreview;
        _accessibleSummary = accessibleSummary;
        _rawText = rawText;
        _relativeTime = relativeTime;
        _isPinned = isPinned;
        _sectionHeader = sectionHeader;
    }

    public Guid Id { get; }

    [ObservableProperty]
    private string _previewText;

    [ObservableProperty]
    private string _displayPreview;

    [ObservableProperty]
    private string _accessibleSummary;

    [ObservableProperty]
    private string _rawText;

    [ObservableProperty]
    private string _relativeTime;

    [ObservableProperty]
    private bool _isPinned;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private string _sectionHeader;

    public bool HasSectionHeader => !string.IsNullOrEmpty(SectionHeader);

    partial void OnSectionHeaderChanged(string value) => OnPropertyChanged(nameof(HasSectionHeader));

    public void Update(
        string previewText,
        string displayPreview,
        string accessibleSummary,
        string rawText,
        string relativeTime,
        bool isPinned,
        string sectionHeader)
    {
        PreviewText = previewText;
        DisplayPreview = displayPreview;
        AccessibleSummary = accessibleSummary;
        RawText = rawText;
        RelativeTime = relativeTime;
        IsPinned = isPinned;
        SectionHeader = sectionHeader;
    }
}

/// <summary>
/// View model driving Moxi's privacy-first, opt-in, memory-only clipboard history widget.
/// </summary>
public sealed partial class ClipboardViewModel : ObservableObject, IDisposable
{
    private readonly IClipboardService _clipboardService;
    private readonly ClipboardHistory _history;
    private long _historyRevision;
    private bool _disposed;

    public long HistoryRevision => Volatile.Read(ref _historyRevision);

    [ObservableProperty]
    private bool _isEnabled;

    [ObservableProperty]
    private bool _isPaused;

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private ClipboardEntryItem? _selectedEntry;

    [ObservableProperty]
    private bool _isConfirmingClear;

    [ObservableProperty]
    private bool _isConfirmingDisable;

    [ObservableProperty]
    private bool _hasRegistrationError;

    [ObservableProperty]
    private string _registrationErrorMessage = string.Empty;

    [ObservableProperty]
    private string _feedbackText = string.Empty;

    [ObservableProperty]
    private bool _hasFeedback;

    [ObservableProperty]
    private bool _isFeedbackError;

    [ObservableProperty]
    private bool _hasEntries;

    [ObservableProperty]
    private bool _isEmptyAfterSearch;

    [ObservableProperty]
    private int _totalHistoryCount;

    private CancellationTokenSource? _feedbackCts;
    private int _preferredSelectionIndex = -1;

    public event EventHandler? HistoryClearedOrDisabled;

    public ClipboardViewModel(IClipboardService clipboardService, ClipboardHistory? history = null)
    {
        _clipboardService = clipboardService;
        _history = history ?? new ClipboardHistory();
        _clipboardService.TextCaptured += OnTextCaptured;
        RefreshList();
    }

    public ObservableCollection<ClipboardEntryItem> Entries { get; } = [];

    public bool NeedsConsent => !IsEnabled;

    public bool HasSearchQuery => !string.IsNullOrEmpty(SearchQuery);

    public bool HasHistoryEntries => TotalHistoryCount > 0;

    public string PauseButtonLabel => IsPaused ? "Resume" : "Pause";

    public string PauseMenuLabel => IsPaused ? "Resume monitoring" : "Pause monitoring";

    public string EntryCountText => $"{TotalHistoryCount}/{ClipboardOptions.DefaultMaxEntries}";

    public string StatusBadgeText => !IsEnabled
        ? "Off"
        : IsPaused
            ? "Paused"
            : $"Memory only · {EntryCountText}";

    partial void OnSearchQueryChanged(string value)
    {
        OnPropertyChanged(nameof(HasSearchQuery));
        RefreshList();
    }

    partial void OnTotalHistoryCountChanged(int value)
    {
        OnPropertyChanged(nameof(HasHistoryEntries));
        OnPropertyChanged(nameof(EntryCountText));
        OnPropertyChanged(nameof(StatusBadgeText));
    }

    partial void OnSelectedEntryChanged(ClipboardEntryItem? value)
    {
        for (var i = 0; i < Entries.Count; i++)
        {
            Entries[i].IsSelected = ReferenceEquals(Entries[i], value);
        }
    }

    partial void OnIsEnabledChanged(bool value)
    {
        OnPropertyChanged(nameof(NeedsConsent));
        OnPropertyChanged(nameof(StatusBadgeText));
    }

    partial void OnIsPausedChanged(bool value)
    {
        OnPropertyChanged(nameof(PauseButtonLabel));
        OnPropertyChanged(nameof(PauseMenuLabel));
        OnPropertyChanged(nameof(StatusBadgeText));
    }

    public void RefreshRelativeTimes() => RefreshRelativeTimes(DateTimeOffset.UtcNow);

    public void RefreshRelativeTimes(DateTimeOffset nowUtc)
    {
        if (Entries.Count == 0)
        {
            return;
        }

        var snapshot = _history.Search(SearchQuery);
        if (snapshot.Count != Entries.Count)
        {
            RefreshList(nowUtc);
            return;
        }

        for (var i = 0; i < Entries.Count; i++)
        {
            if (Entries[i].Id != snapshot[i].Id)
            {
                RefreshList(nowUtc);
                return;
            }

            Entries[i].RelativeTime = FormatRelativeTime(snapshot[i].CopiedAtUtc, nowUtc);
        }
    }

    public void RefreshList() => RefreshList(DateTimeOffset.UtcNow);

    public void RefreshList(DateTimeOffset nowUtc)
    {
        TotalHistoryCount = _history.Count;
        var previousSelectedId = SelectedEntry?.Id;
        var matches = _history.Search(SearchQuery);
        if (matches.Count == 0)
        {
            if (Entries.Count > 0)
            {
                Entries.Clear();
            }

            HasEntries = false;
            IsEmptyAfterSearch = !string.IsNullOrWhiteSpace(SearchQuery);
            SelectedEntry = null;
            _preferredSelectionIndex = -1;
            return;
        }

        // Remove entries no longer present in matches (reverse order avoids index shifts).
        for (var i = Entries.Count - 1; i >= 0; i--)
        {
            var existingId = Entries[i].Id;
            var stillPresent = false;
            for (var m = 0; m < matches.Count; m++)
            {
                if (matches[m].Id == existingId)
                {
                    stillPresent = true;
                    break;
                }
            }

            if (!stillPresent)
            {
                Entries.RemoveAt(i);
            }
        }

        // Reconcile remaining and newly added entries in place with Pinned/Recent section headers.
        // Existing items keep their cached preview strings since Text is immutable per entry Id.
        var sawPinnedHeader = false;
        var sawRecentHeader = false;
        var hasAnyPinned = false;
        for (var m = 0; m < matches.Count; m++)
        {
            if (matches[m].IsPinned)
            {
                hasAnyPinned = true;
                break;
            }
        }

        for (var i = 0; i < matches.Count; i++)
        {
            var e = matches[i];
            var relTime = FormatRelativeTime(e.CopiedAtUtc, nowUtc);
            var sectionHeader = string.Empty;
            if (e.IsPinned && !sawPinnedHeader)
            {
                sectionHeader = "Pinned";
                sawPinnedHeader = true;
            }
            else if (!e.IsPinned && hasAnyPinned && !sawRecentHeader)
            {
                sectionHeader = "Recent";
                sawRecentHeader = true;
            }

            if (i < Entries.Count && Entries[i].Id == e.Id)
            {
                Entries[i].RelativeTime = relTime;
                Entries[i].IsPinned = e.IsPinned;
                Entries[i].SectionHeader = sectionHeader;
                continue;
            }

            var existingIndex = -1;
            for (var j = i + 1; j < Entries.Count; j++)
            {
                if (Entries[j].Id == e.Id)
                {
                    existingIndex = j;
                    break;
                }
            }

            if (existingIndex >= 0)
            {
                Entries[existingIndex].RelativeTime = relTime;
                Entries[existingIndex].IsPinned = e.IsPinned;
                Entries[existingIndex].SectionHeader = sectionHeader;
                Entries.Move(existingIndex, i);
            }
            else
            {
                Entries.Insert(i, new ClipboardEntryItem(
                    e.Id,
                    e.PreviewText,
                    e.DisplayPreview,
                    e.AccessibleSummary,
                    e.Text,
                    relTime,
                    e.IsPinned,
                    sectionHeader));
            }
        }

        HasEntries = Entries.Count > 0;
        IsEmptyAfterSearch = false;

        if (previousSelectedId is not null)
        {
            var preserved = Entries.FirstOrDefault(e => e.Id == previousSelectedId.Value);
            if (preserved is not null)
            {
                SelectedEntry = preserved;
                _preferredSelectionIndex = -1;
                return;
            }
        }

        if (_preferredSelectionIndex >= 0 && Entries.Count > 0)
        {
            var clamped = Math.Clamp(_preferredSelectionIndex, 0, Entries.Count - 1);
            SelectedEntry = Entries[clamped];
            _preferredSelectionIndex = -1;
            return;
        }

        _preferredSelectionIndex = -1;
        SelectedEntry = Entries[0];
    }

    [RelayCommand]
    private void Enable()
    {
        if (IsEnabled)
        {
            return;
        }

        if (!_clipboardService.StartMonitoring())
        {
            IsEnabled = false;
            IsPaused = false;
            HasRegistrationError = true;
            RegistrationErrorMessage = "Could not register clipboard listener. Click Retry to try again.";
            ShowFeedback("Registration failed");
            return;
        }

        HasRegistrationError = false;
        RegistrationErrorMessage = string.Empty;
        IsEnabled = true;
        IsPaused = false;
        ShowFeedback("Monitoring enabled");
        RefreshList();
    }

    [RelayCommand]
    private void RequestDisable()
    {
        IsConfirmingClear = false;
        IsConfirmingDisable = true;
    }

    [RelayCommand]
    private void CancelDisable() => IsConfirmingDisable = false;

    [RelayCommand]
    private void ConfirmDisable() => DisableAndErase();

    [RelayCommand]
    private void DisableAndErase()
    {
        _clipboardService.StopMonitoring();
        _clipboardService.ClearSuppressionState();
        _history.Clear(includePinned: true);
        SearchQuery = string.Empty;
        SelectedEntry = null;
        IsConfirmingClear = false;
        IsConfirmingDisable = false;
        HasRegistrationError = false;
        RegistrationErrorMessage = string.Empty;
        IsEnabled = false;
        IsPaused = false;
        ShowFeedback("Disabled & erased");
        RefreshList();
        HistoryClearedOrDisabled?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void TogglePause()
    {
        if (!IsEnabled)
        {
            return;
        }

        var next = !IsPaused;
        IsPaused = next;
        _clipboardService.SetPaused(next);
        ShowFeedback(next ? "Monitoring paused" : "Monitoring resumed");
    }

    [RelayCommand]
    private void CopyEntry(ClipboardEntryItem? item)
    {
        var target = item ?? SelectedEntry;
        if (target is null)
        {
            return;
        }

        if (_clipboardService.TrySetText(target.RawText))
        {
            ShowFeedback("Copied", isError: false, autoClearMs: 2200);
        }
        else
        {
            ShowFeedback("Clipboard busy", isError: true, autoClearMs: 3000);
        }
    }

    [RelayCommand]
    private void ClearSearch()
    {
        if (!string.IsNullOrEmpty(SearchQuery))
        {
            SearchQuery = string.Empty;
        }
    }

    [RelayCommand]
    private void TogglePin(ClipboardEntryItem? item)
    {
        var target = item ?? SelectedEntry;
        if (target is null)
        {
            return;
        }

        _history.TogglePin(target.Id);
        RefreshList();
    }

    [RelayCommand]
    private void DeleteEntry(ClipboardEntryItem? item)
    {
        var target = item ?? SelectedEntry;
        if (target is null)
        {
            return;
        }

        _preferredSelectionIndex = ReferenceEquals(target, SelectedEntry)
            ? Entries.IndexOf(target)
            : -1;
        _history.Remove(target.Id);
        RefreshList();
    }

    [RelayCommand]
    private void RequestClear()
    {
        if (_history.Count == 0)
        {
            return;
        }

        IsConfirmingDisable = false;
        IsConfirmingClear = true;
    }

    [RelayCommand]
    private void ConfirmClear()
    {
        _clipboardService.CancelPendingCaptures();
        _clipboardService.ClearSuppressionState();
        _history.Clear(includePinned: true);
        SearchQuery = string.Empty;
        SelectedEntry = null;
        IsConfirmingClear = false;
        ShowFeedback("Cleared");
        RefreshList();
        HistoryClearedOrDisabled?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void CancelClear() => IsConfirmingClear = false;

    public void MoveSelection(int delta)
    {
        if (Entries.Count == 0)
        {
            return;
        }

        var index = SelectedEntry is null ? -1 : Entries.IndexOf(SelectedEntry);
        var next = Math.Clamp(index + delta, 0, Entries.Count - 1);
        SelectedEntry = Entries[next];
    }

    public void ClearFeedback()
    {
        _feedbackCts?.Cancel();
        _feedbackCts?.Dispose();
        _feedbackCts = null;
        FeedbackText = string.Empty;
        HasFeedback = false;
        IsFeedbackError = false;
    }

    public void ShowFeedback(string message, bool isError = false, int autoClearMs = 0)
    {
        _feedbackCts?.Cancel();
        _feedbackCts?.Dispose();
        _feedbackCts = null;

        FeedbackText = message;
        IsFeedbackError = isError;
        HasFeedback = !string.IsNullOrEmpty(message);

        if (autoClearMs > 0 && HasFeedback && !_disposed && SynchronizationContext.Current is not null)
        {
            var cts = new CancellationTokenSource();
            _feedbackCts = cts;
            _ = AutoClearFeedbackAsync(autoClearMs, cts.Token);
        }
    }

    private async Task AutoClearFeedbackAsync(int delayMs, CancellationToken token)
    {
        try
        {
            await Task.Delay(delayMs, token);
            if (!token.IsCancellationRequested && !_disposed)
            {
                FeedbackText = string.Empty;
                HasFeedback = false;
                IsFeedbackError = false;
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _feedbackCts?.Cancel();
        _feedbackCts?.Dispose();
        _feedbackCts = null;
        _clipboardService.TextCaptured -= OnTextCaptured;
    }

    private void OnTextCaptured(object? sender, ClipboardCapture e)
    {
        if (_disposed || !IsEnabled || IsPaused)
        {
            return;
        }

        if (_history.Add(e.Text, e.CapturedAtUtc, e.IsExcludedBySource, e.CanIncludeInHistory) is null)
        {
            return;
        }

        Interlocked.Increment(ref _historyRevision);

        if (System.Windows.Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(() => RefreshList());
            return;
        }

        RefreshList();
    }

    public static string FormatRelativeTime(DateTimeOffset copiedAtUtc, DateTimeOffset nowUtc)
    {
        var elapsed = nowUtc - copiedAtUtc;
        if (elapsed.TotalSeconds < 60)
        {
            return "Now";
        }

        if (elapsed.TotalMinutes < 60)
        {
            return $"{(int)elapsed.TotalMinutes}m";
        }

        if (elapsed.TotalHours < 24)
        {
            return $"{(int)elapsed.TotalHours}h";
        }

        return $"{(int)elapsed.TotalDays}d";
    }
}
