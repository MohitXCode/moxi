using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Moxi.Core.Clipboard;

namespace Moxi.App.ViewModels;

/// <summary>
/// Presentation row model for an individual in-memory clipboard history entry.
/// </summary>
public sealed record ClipboardEntryItem(
    Guid Id,
    string PreviewText,
    string RawText,
    string RelativeTime,
    bool IsPinned);

/// <summary>
/// View model driving Moxi's privacy-first, opt-in, memory-only clipboard history widget.
/// </summary>
public sealed partial class ClipboardViewModel : ObservableObject, IDisposable
{
    private readonly IClipboardService _clipboardService;
    private readonly ClipboardHistory _history;
    private bool _disposed;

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
    private bool _hasEntries;

    [ObservableProperty]
    private bool _isEmptyAfterSearch;

    public ClipboardViewModel(IClipboardService clipboardService, ClipboardHistory? history = null)
    {
        _clipboardService = clipboardService;
        _history = history ?? new ClipboardHistory();
        _clipboardService.TextCaptured += OnTextCaptured;
        RefreshList();
    }

    public ObservableCollection<ClipboardEntryItem> Entries { get; } = [];

    public bool NeedsConsent => !IsEnabled;

    public string PauseButtonLabel => IsPaused ? "Resume monitoring" : "Pause monitoring";

    public string StatusBadgeText => !IsEnabled
        ? "Disabled"
        : IsPaused
            ? "Paused"
            : "Active (memory only)";

    partial void OnSearchQueryChanged(string value) => RefreshList();

    partial void OnIsEnabledChanged(bool value)
    {
        OnPropertyChanged(nameof(NeedsConsent));
        OnPropertyChanged(nameof(StatusBadgeText));
    }

    partial void OnIsPausedChanged(bool value)
    {
        OnPropertyChanged(nameof(PauseButtonLabel));
        OnPropertyChanged(nameof(StatusBadgeText));
    }

    public void RefreshList() => RefreshList(DateTimeOffset.UtcNow);

    public void RefreshList(DateTimeOffset nowUtc)
    {
        var matches = _history.Search(SearchQuery);
        Entries.Clear();
        for (var i = 0; i < matches.Count; i++)
        {
            var e = matches[i];
            Entries.Add(new ClipboardEntryItem(
                e.Id,
                e.PreviewText,
                e.Text,
                FormatRelativeTime(e.CopiedAtUtc, nowUtc),
                e.IsPinned));
        }

        HasEntries = Entries.Count > 0;
        IsEmptyAfterSearch = !HasEntries && !string.IsNullOrWhiteSpace(SearchQuery);

        if (Entries.Count > 0 && (SelectedEntry is null || !Entries.Any(e => e.Id == SelectedEntry.Id)))
        {
            SelectedEntry = Entries[0];
        }
        else if (Entries.Count == 0)
        {
            SelectedEntry = null;
        }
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
            ShowFeedback("Copied");
        }
        else
        {
            ShowFeedback("Clipboard busy");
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
        FeedbackText = string.Empty;
        HasFeedback = false;
    }

    public void ShowFeedback(string message)
    {
        FeedbackText = message;
        HasFeedback = !string.IsNullOrEmpty(message);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _clipboardService.TextCaptured -= OnTextCaptured;
        _disposed = true;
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
