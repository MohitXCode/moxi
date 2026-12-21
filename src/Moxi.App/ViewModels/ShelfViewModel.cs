using System.Collections.ObjectModel;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Moxi.Core.Shelf;

namespace Moxi.App.ViewModels;

/// <summary>
/// Observable row item for a file or folder reference held on the File Shelf.
/// </summary>
public sealed partial class ShelfItemViewModel : ObservableObject
{
    [ObservableProperty]
    private bool _isSelected;

    public ShelfItemViewModel(ShelfItem item, ImageSource? icon)
    {
        Item = item;
        Icon = icon;
    }

    public ShelfItem Item { get; }

    public Guid Id => Item.Id;

    public string FullPath => Item.FullPath;

    public string FileName => Item.FileName;

    public bool IsDirectory => Item.IsDirectory;

    public bool IsAvailable => Item.IsAvailable;

    public bool IsUnavailable => !Item.IsAvailable;

    public ImageSource? Icon { get; }

    public bool HasIcon => Icon is not null;

    public string SecondaryText => Item.Status switch
    {
        ShelfItemStatus.Unavailable => "Unavailable",
        ShelfItemStatus.UnsupportedLocation => "Unsupported",
        _ => Item.FormattedSize,
    };
}

/// <summary>
/// View model driving Moxi's temporary, memory-only File Shelf widget.
/// </summary>
public sealed partial class ShelfViewModel : ObservableObject, IDisposable
{
    private readonly FileShelf _shelf;
    private readonly IShellFileService _shellFileService;
    private readonly Func<string, bool, ImageSource?> _iconLookup;
    private int _selectionAnchorIndex = -1;
    private CancellationTokenSource? _refreshCts;
    private CancellationTokenSource _clearCts = new();
    private bool _disposed;

    [ObservableProperty]
    private bool _isEmpty = true;

    [ObservableProperty]
    private bool _hasItems;

    [ObservableProperty]
    private bool _isDropTargetActive;

    [ObservableProperty]
    private bool _isConfirmingClear;

    [ObservableProperty]
    private string _capacityText = "0/12";

    [ObservableProperty]
    private string _footerCountText = "0 items";

    [ObservableProperty]
    private string _feedbackText = string.Empty;

    [ObservableProperty]
    private bool _hasFeedback;

    public ShelfViewModel(
        FileShelf shelf,
        IShellFileService shellFileService,
        Func<string, bool, ImageSource?>? iconLookup = null)
    {
        _shelf = shelf;
        _shellFileService = shellFileService;
        _iconLookup = iconLookup ?? (static (_, _) => null);
        Refresh();
    }

    public ObservableCollection<ShelfItemViewModel> Items { get; } = [];

    public int MaxItems => _shelf.MaxItems;

    public int Count => _shelf.Count;

    public IReadOnlySet<string> GetNormalizedPathSet() => _shelf.GetNormalizedPathSet();

    public ShelfAddResult AddPaths(IEnumerable<string> paths)
    {
        CancelPendingRefresh();
        var result = _shelf.AddRange(paths, _shellFileService, DateTimeOffset.UtcNow);
        Refresh();
        ApplyAddFeedback(result);
        return result;
    }

    public async Task<ShelfAddResult> AddPathsAsync(
        IEnumerable<string> paths,
        CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            return new ShelfAddResult(0, 0, 0, 0, WasInvalidated: true);
        }

        CancelPendingRefresh();
        var clearToken = Volatile.Read(ref _clearCts).Token;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, clearToken);

        try
        {
            var result = await _shelf.AddRangeAsync(
                paths,
                _shellFileService,
                DateTimeOffset.UtcNow,
                cancellationToken: linked.Token);

            if (linked.IsCancellationRequested || result.WasInvalidated || _disposed)
            {
                return new ShelfAddResult(0, 0, 0, 0, WasInvalidated: true);
            }

            Refresh();
            ApplyAddFeedback(result);
            return result;
        }
        catch (OperationCanceledException)
        {
            return new ShelfAddResult(0, 0, 0, 0, WasInvalidated: true);
        }
    }

    public void SetRejectedDropFeedback(
        IReadOnlyList<string>? paths,
        int currentCount,
        int maxItems,
        IReadOnlySet<string> existingPaths)
    {
        if (currentCount >= maxItems)
        {
            ShowFeedback($"Shelf full ({currentCount}/{maxItems})");
            return;
        }

        if (paths is not null && paths.Count > 0 &&
            paths.All(p => !string.IsNullOrWhiteSpace(p) && existingPaths.Contains(p.Trim())))
        {
            ShowFeedback("Already on shelf");
            return;
        }

        ShowFeedback("Unsupported location");
    }

    private void ApplyAddFeedback(ShelfAddResult result)
    {
        if (result.AddedCount > 0 && result.CapacitySkippedCount > 0)
        {
            ShowFeedback($"Added {result.AddedCount} · Shelf full ({_shelf.Count}/{_shelf.MaxItems})");
        }
        else if (result.AddedCount > 0 && result.RejectedCount > 0)
        {
            ShowFeedback($"Added {result.AddedCount} · {result.RejectedCount} skipped");
        }
        else if (result.AddedCount > 0)
        {
            ShowFeedback(result.AddedCount == 1 ? "Added 1 item" : $"Added {result.AddedCount} items");
        }
        else if (result.CapacitySkippedCount > 0)
        {
            ShowFeedback($"Shelf full ({_shelf.Count}/{_shelf.MaxItems})");
        }
        else if (result.DuplicateCount > 0)
        {
            ShowFeedback("Already on shelf");
        }
        else if (result.RejectedCount > 0)
        {
            ShowFeedback("Unsupported location");
        }
    }

    public void Refresh()
    {
        var selectedIds = Items.Where(static i => i.IsSelected).Select(static i => i.Id).ToHashSet();
        var current = _shelf.GetAll();

        Items.Clear();
        for (var i = 0; i < current.Count; i++)
        {
            var item = current[i];
            var icon = _iconLookup(item.Extension, item.IsDirectory);
            var vm = new ShelfItemViewModel(item, icon)
            {
                IsSelected = selectedIds.Contains(item.Id),
            };
            Items.Add(vm);
        }

        HasItems = Items.Count > 0;
        IsEmpty = !HasItems;
        CapacityText = $"{Items.Count}/{_shelf.MaxItems}";
        FooterCountText = Items.Count == 1 ? "1 item" : $"{Items.Count} items";
    }

    public void RefreshStatuses()
    {
        CancelPendingRefresh();
        _shelf.RefreshStatuses(_shellFileService);
        Refresh();
    }

    public async Task RefreshStatusesAsync(CancellationToken cancellationToken = default)
    {
        CancelPendingRefresh();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _refreshCts = linked;
        var token = linked.Token;

        try
        {
            await _shelf.RefreshStatusesAsync(_shellFileService, cancellationToken: token);
            if (!token.IsCancellationRequested)
            {
                Refresh();
            }
        }
        catch (OperationCanceledException)
        {
            // Cancelled by a newer mutation or shutdown — ignore stale refresh.
        }
        finally
        {
            if (ReferenceEquals(_refreshCts, linked))
            {
                _refreshCts = null;
            }
        }
    }

    private void CancelPendingRefresh()
    {
        var cts = Interlocked.Exchange(ref _refreshCts, null);
        if (cts is not null)
        {
            cts.Cancel();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CancelPendingRefresh();
        var oldClear = Interlocked.Exchange(ref _clearCts, new CancellationTokenSource());
        oldClear.Cancel();
        oldClear.Dispose();
    }

    public void SelectSingle(ShelfItemViewModel item)
    {
        for (var i = 0; i < Items.Count; i++)
        {
            Items[i].IsSelected = ReferenceEquals(Items[i], item);
        }

        _selectionAnchorIndex = Items.IndexOf(item);
    }

    public void ToggleSelect(ShelfItemViewModel item)
    {
        item.IsSelected = !item.IsSelected;
        _selectionAnchorIndex = Items.IndexOf(item);
    }

    public void SelectRange(ShelfItemViewModel target)
    {
        var targetIndex = Items.IndexOf(target);
        if (targetIndex < 0)
        {
            return;
        }

        var anchor = _selectionAnchorIndex >= 0 && _selectionAnchorIndex < Items.Count
            ? _selectionAnchorIndex
            : targetIndex;

        var start = Math.Min(anchor, targetIndex);
        var end = Math.Max(anchor, targetIndex);

        for (var i = 0; i < Items.Count; i++)
        {
            Items[i].IsSelected = i >= start && i <= end;
        }
    }

    public void SelectAll()
    {
        for (var i = 0; i < Items.Count; i++)
        {
            Items[i].IsSelected = true;
        }
    }

    public void ClearSelection()
    {
        for (var i = 0; i < Items.Count; i++)
        {
            Items[i].IsSelected = false;
        }

        _selectionAnchorIndex = -1;
    }

    /// <summary>
    /// Returns candidate paths strictly from in-memory state (no disk I/O).
    /// </summary>
    public string[] GetCandidateDragPaths(ShelfItemViewModel primary)
    {
        var candidates = primary.IsSelected
            ? Items.Where(static i => i.IsSelected && i.IsAvailable).Select(static i => i.FullPath).ToArray()
            : primary.IsAvailable ? [primary.FullPath] : [];
        return candidates;
    }

    /// <summary>
    /// Asynchronously validates candidate paths off the UI thread before initiating an outgoing drag.
    /// Excludes moved/deleted/inaccessible files and refreshes item status when availability changes.
    /// </summary>
    public async Task<string[]> ValidateDragPathsAsync(
        IReadOnlyList<string> candidatePaths,
        CancellationToken cancellationToken = default)
    {
        if (candidatePaths.Count == 0 || _disposed)
        {
            return [];
        }

        var (valid, statusChanged) = await Task.Run(() =>
        {
            var results = new List<string>(candidatePaths.Count);
            var changed = false;

            for (var i = 0; i < candidatePaths.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var path = candidatePaths[i];
                var meta = _shellFileService.InspectPath(path);
                if (meta is null || meta.Status != ShelfItemStatus.Available)
                {
                    changed = true;
                    continue;
                }

                results.Add(meta.NormalizedPath);
            }

            return (results.ToArray(), changed);
        }, cancellationToken);

        if (cancellationToken.IsCancellationRequested || _disposed)
        {
            return [];
        }

        if (statusChanged)
        {
            await RefreshStatusesAsync(cancellationToken);
            if (valid.Length == 0)
            {
                ShowFeedback("File unavailable");
            }
        }

        return valid;
    }

    public string[] GetDragPaths(ShelfItemViewModel primary)
    {
        var candidates = primary.IsSelected
            ? Items.Where(static i => i.IsSelected).ToArray()
            : [primary];

        var valid = new List<string>(candidates.Length);
        var statusChanged = false;

        foreach (var candidate in candidates)
        {
            if (!candidate.IsAvailable)
            {
                continue;
            }

            // Revalidate right before outgoing drag so moved/deleted files are not handed to external apps.
            var meta = _shellFileService.InspectPath(candidate.FullPath);
            if (meta is null || meta.Status != ShelfItemStatus.Available)
            {
                statusChanged = true;
                continue;
            }

            valid.Add(meta.NormalizedPath);
        }

        if (statusChanged)
        {
            RefreshStatuses();
            if (valid.Count == 0)
            {
                ShowFeedback("File unavailable");
            }
        }

        return [.. valid];
    }

    [RelayCommand]
    private void RemoveItem(ShelfItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        CancelPendingRefresh();
        _shelf.Remove(item.Id);
        Refresh();
    }

    [RelayCommand]
    private void RemoveSelected()
    {
        var ids = Items.Where(static i => i.IsSelected).Select(static i => i.Id).ToArray();
        if (ids.Length == 0)
        {
            return;
        }

        CancelPendingRefresh();
        _shelf.RemoveMany(ids);
        _selectionAnchorIndex = -1;
        ShowFeedback(ids.Length == 1 ? "Removed 1 reference" : $"Removed {ids.Length} references");
        Refresh();
    }

    [RelayCommand]
    private void RevealItem(ShelfItemViewModel? item)
    {
        if (item is null || !item.IsAvailable)
        {
            return;
        }

        if (!_shellFileService.RevealInExplorer(item.FullPath))
        {
            ShowFeedback("Location unavailable");
        }
    }

    [RelayCommand]
    private void RequestClear()
    {
        if (_shelf.Count == 0)
        {
            return;
        }

        IsConfirmingClear = true;
    }

    [RelayCommand]
    private void ConfirmClear()
    {
        CancelPendingRefresh();
        var oldClear = Interlocked.Exchange(ref _clearCts, new CancellationTokenSource());
        oldClear.Cancel();
        oldClear.Dispose();
        _shelf.Clear();
        IsConfirmingClear = false;
        _selectionAnchorIndex = -1;
        ShowFeedback("Shelf cleared");
        Refresh();
    }

    [RelayCommand]
    private void CancelClear() => IsConfirmingClear = false;

    public void ShowFeedback(string message)
    {
        FeedbackText = message;
        HasFeedback = !string.IsNullOrEmpty(message);
    }

    public void ClearFeedback()
    {
        FeedbackText = string.Empty;
        HasFeedback = false;
    }
}
