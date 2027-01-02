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

    public ShelfItemViewModel(ShelfItem item, ImageSource? icon, string parentFolderHint = "")
    {
        Item = item;
        Icon = icon;
        ParentFolderHint = parentFolderHint;

        var (category, badge, typeLabel) = ShelfFilePresentation.Classify(item.Extension, item.IsDirectory);
        Category = category;
        BadgeText = badge;
        TypeLabel = typeLabel;

        var (stem, ext) = ShelfFilePresentation.SplitDisplayName(item.FileName, item.Extension, item.IsDirectory);
        StemText = stem;
        ExtensionText = ext;
    }

    public ShelfItem Item { get; }

    public Guid Id => Item.Id;

    public string FullPath => Item.FullPath;

    public string FileName => Item.FileName;

    public string StemText { get; }

    public string ExtensionText { get; }

    public ShelfFileCategory Category { get; }

    public string BadgeText { get; }

    public string TypeLabel { get; }

    public string ParentFolderHint { get; }

    public bool IsDirectory => Item.IsDirectory;

    public bool IsAvailable => Item.IsAvailable;

    public bool IsUnavailable => !Item.IsAvailable;

    public bool IsAccessDenied => Item.Status == ShelfItemStatus.Unavailable && Item.UnavailableReason == ShelfUnavailableReason.AccessDenied;

    public ImageSource? Icon { get; }

    public bool HasIcon => Icon is not null;

    public string SecondaryText
    {
        get
        {
            var baseText = Item.Status switch
            {
                ShelfItemStatus.Unavailable => IsAccessDenied
                    ? "Access denied"
                    : Item.IsDirectory ? "Folder missing" : "File missing",
                ShelfItemStatus.UnsupportedLocation => "Unsupported",
                _ => Item.IsDirectory
                    ? "Folder"
                    : string.IsNullOrEmpty(Item.FormattedSize)
                        ? TypeLabel
                        : $"{TypeLabel} · {Item.FormattedSize}",
            };

            return string.IsNullOrEmpty(ParentFolderHint)
                ? baseText
                : $"{baseText} · {ParentFolderHint}";
        }
    }

    public string AccessibleName => $"{FileName}, {SecondaryText}";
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
    private long _contentRevision;
    private bool _disposed;

    public long ContentRevision => Volatile.Read(ref _contentRevision);

    [ObservableProperty]
    private bool _isEmpty = true;

    [ObservableProperty]
    private bool _hasItems;

    [ObservableProperty]
    private bool _isDropTargetActive;

    [ObservableProperty]
    private bool _isDropTargetRejected;

    [ObservableProperty]
    private string _dropTargetText = "Drop files to add";

    [ObservableProperty]
    private bool _isConfirmingClear;

    [ObservableProperty]
    private bool _showDropMoreHint;

    [ObservableProperty]
    private ShelfItemViewModel? _selectedItem;

    partial void OnIsConfirmingClearChanged(bool value)
    {
        ShowDropMoreHint = HasItems && Count < MaxItems && !value;
    }

    [ObservableProperty]
    private string _capacityText = "0/12";

    [ObservableProperty]
    private string _footerCountText = "0 items";

    [ObservableProperty]
    private string _footerSummaryText = "0 of 12 items";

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
        if (result.AddedCount > 0)
        {
            Interlocked.Increment(ref _contentRevision);
        }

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

            if (result.AddedCount > 0)
            {
                Interlocked.Increment(ref _contentRevision);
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

    public event EventHandler? ShelfClearedOrEmptied;

    public void Refresh(Guid? preferredSelectionId = null)
    {
        HashSet<Guid>? selectedIds = null;
        for (var i = 0; i < Items.Count; i++)
        {
            if (Items[i].IsSelected)
            {
                selectedIds ??= [];
                selectedIds.Add(Items[i].Id);
            }
        }

        var activeId = preferredSelectionId ?? SelectedItem?.Id;
        var current = _shelf.GetAll();

        Dictionary<string, int>? nameCounts = null;
        if (current.Count > 1)
        {
            nameCounts = new Dictionary<string, int>(current.Count, StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < current.Count; i++)
            {
                var name = current[i].FileName;
                nameCounts[name] = nameCounts.TryGetValue(name, out var c) ? c + 1 : 1;
            }
        }

        Items.Clear();
        ShelfItemViewModel? nextSelected = null;
        for (var i = 0; i < current.Count; i++)
        {
            var item = current[i];
            var icon = _iconLookup(item.Extension, item.IsDirectory);
            var folderHint = nameCounts is not null && nameCounts.TryGetValue(item.FileName, out var count) && count > 1
                ? ShelfFilePresentation.GetParentFolderLabel(item.FullPath)
                : string.Empty;

            var isSel = (selectedIds is not null && selectedIds.Contains(item.Id))
                || (preferredSelectionId.HasValue && item.Id == preferredSelectionId.Value);
            var vm = new ShelfItemViewModel(item, icon, folderHint)
            {
                IsSelected = isSel,
            };
            Items.Add(vm);
            if (activeId.HasValue && item.Id == activeId.Value)
            {
                nextSelected = vm;
            }
        }

        SelectedItem = nextSelected;
        HasItems = Items.Count > 0;
        IsEmpty = !HasItems;
        ShowDropMoreHint = HasItems && Items.Count < _shelf.MaxItems && !IsConfirmingClear;
        CapacityText = $"{Items.Count}/{_shelf.MaxItems}";
        FooterCountText = Items.Count == 1 ? "1 item" : $"{Items.Count} items";
        FooterSummaryText = $"{Items.Count} of {_shelf.MaxItems} items";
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
        SelectedItem = _selectionAnchorIndex >= 0 ? item : null;
    }

    public void ToggleSelect(ShelfItemViewModel item)
    {
        item.IsSelected = !item.IsSelected;
        _selectionAnchorIndex = Items.IndexOf(item);
        SelectedItem = _selectionAnchorIndex >= 0 ? item : null;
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

        SelectedItem = target;
    }

    public void SelectAll()
    {
        for (var i = 0; i < Items.Count; i++)
        {
            Items[i].IsSelected = true;
        }

        if (Items.Count > 0 && SelectedItem is null)
        {
            SelectedItem = Items[0];
            _selectionAnchorIndex = 0;
        }
    }

    public void ClearSelection()
    {
        for (var i = 0; i < Items.Count; i++)
        {
            Items[i].IsSelected = false;
        }

        _selectionAnchorIndex = -1;
        SelectedItem = null;
    }

    public void MoveSelection(int delta, bool extendRange = false)
    {
        if (Items.Count == 0)
        {
            return;
        }

        var currentIndex = SelectedItem is not null ? Items.IndexOf(SelectedItem) : -1;
        if (currentIndex < 0)
        {
            currentIndex = Items.ToList().FindIndex(static i => i.IsSelected);
        }

        var nextIndex = currentIndex < 0
            ? (delta >= 0 ? 0 : Items.Count - 1)
            : Math.Clamp(currentIndex + delta, 0, Items.Count - 1);

        var target = Items[nextIndex];
        if (extendRange)
        {
            SelectRange(target);
        }
        else
        {
            SelectSingle(target);
        }
    }

    public void MoveSelectionToBoundary(bool toEnd, bool extendRange = false)
    {
        if (Items.Count == 0)
        {
            return;
        }

        var target = toEnd ? Items[^1] : Items[0];
        if (extendRange)
        {
            SelectRange(target);
        }
        else
        {
            SelectSingle(target);
        }
    }

    public readonly record struct ShelfDragCandidate(Guid Id, string FullPath);

    public sealed record ShelfDragRequest(long ClearGeneration, ShelfDragCandidate[] Candidates);

    /// <summary>
    /// Captures candidate entry identities and shelf clear-generation strictly from in-memory state.
    /// </summary>
    public ShelfDragRequest CreateDragRequest(ShelfItemViewModel primary)
    {
        var candidates = primary.IsSelected
            ? Items.Where(static i => i.IsSelected && i.IsAvailable)
                .Select(static i => new ShelfDragCandidate(i.Id, i.FullPath))
                .ToArray()
            : primary.IsAvailable
                ? [new ShelfDragCandidate(primary.Id, primary.FullPath)]
                : [];
        return new ShelfDragRequest(_shelf.ClearGeneration, candidates);
    }

    /// <summary>
    /// Re-verifies in-memory (zero disk I/O) that candidate IDs still belong to the same shelf generation.
    /// </summary>
    public string[] FilterStillEligiblePaths(ShelfDragRequest request, IReadOnlyList<string> validatedPaths)
    {
        if (_disposed || request.ClearGeneration != _shelf.ClearGeneration || validatedPaths.Count == 0)
        {
            return [];
        }

        var activeIds = _shelf.GetActiveItemIds();
        var allowedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < request.Candidates.Length; i++)
        {
            if (activeIds.Contains(request.Candidates[i].Id))
            {
                allowedPaths.Add(request.Candidates[i].FullPath);
            }
        }

        if (allowedPaths.Count == 0)
        {
            return [];
        }

        var result = new List<string>(validatedPaths.Count);
        for (var i = 0; i < validatedPaths.Count; i++)
        {
            if (allowedPaths.Contains(validatedPaths[i]))
            {
                result.Add(validatedPaths[i]);
            }
        }

        return [.. result];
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
    /// Asynchronously validates candidate paths off the UI thread with generation and entry-ID ownership checks.
    /// </summary>
    public async Task<string[]> ValidateDragPathsAsync(
        ShelfDragRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.Candidates.Length == 0 || _disposed || request.ClearGeneration != _shelf.ClearGeneration)
        {
            return [];
        }

        var clearToken = Volatile.Read(ref _clearCts).Token;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, clearToken);
        var token = linked.Token;

        var candidatePaths = new string[request.Candidates.Length];
        for (var i = 0; i < request.Candidates.Length; i++)
        {
            candidatePaths[i] = request.Candidates[i].FullPath;
        }

        var (valid, statusChanged) = await InspectCandidatePathsCoreAsync(candidatePaths, token);
        if (token.IsCancellationRequested || _disposed || request.ClearGeneration != _shelf.ClearGeneration)
        {
            return [];
        }

        var stillOwned = FilterStillEligiblePaths(request, valid);
        if (statusChanged && request.ClearGeneration == _shelf.ClearGeneration && !token.IsCancellationRequested && !_disposed)
        {
            await RefreshStatusesAsync(token);
            if (stillOwned.Length == 0 && !token.IsCancellationRequested && request.ClearGeneration == _shelf.ClearGeneration)
            {
                ShowFeedback("File unavailable");
            }
        }

        return stillOwned;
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

        var startClearGen = _shelf.ClearGeneration;
        var clearToken = Volatile.Read(ref _clearCts).Token;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, clearToken);
        var token = linked.Token;

        var (valid, statusChanged) = await InspectCandidatePathsCoreAsync(candidatePaths, token);

        if (token.IsCancellationRequested || _disposed || startClearGen != _shelf.ClearGeneration)
        {
            return [];
        }

        if (statusChanged)
        {
            await RefreshStatusesAsync(token);
            if (valid.Length == 0 && !token.IsCancellationRequested && startClearGen == _shelf.ClearGeneration)
            {
                ShowFeedback("File unavailable");
            }
        }

        return valid;
    }

    private Task<(string[] Valid, bool StatusChanged)> InspectCandidatePathsCoreAsync(
        IReadOnlyList<string> candidatePaths,
        CancellationToken cancellationToken) =>
        Task.Run(() =>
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
        var removedIndex = Items.IndexOf(item);
        var wasSelected = item.IsSelected || ReferenceEquals(SelectedItem, item);
        Guid? nextId = null;
        if (wasSelected && Items.Count > 1 && removedIndex >= 0)
        {
            var neighborIndex = removedIndex + 1 < Items.Count ? removedIndex + 1 : removedIndex - 1;
            nextId = Items[neighborIndex].Id;
        }

        _shelf.Remove(item.Id);
        ShowFeedback("Removed from shelf");
        Refresh(nextId);
        if (nextId.HasValue && Items.Count > 0)
        {
            _selectionAnchorIndex = Items.IndexOf(SelectedItem!);
        }
        else if (Items.Count == 0)
        {
            _selectionAnchorIndex = -1;
            ShelfClearedOrEmptied?.Invoke(this, EventArgs.Empty);
        }
    }

    [RelayCommand]
    private void RemoveSelected()
    {
        var selectedIndices = new List<int>();
        var ids = new List<Guid>();
        for (var i = 0; i < Items.Count; i++)
        {
            if (Items[i].IsSelected)
            {
                selectedIndices.Add(i);
                ids.Add(Items[i].Id);
            }
        }

        if (ids.Count == 0)
        {
            return;
        }

        Guid? nextId = null;
        var selectedSet = ids.ToHashSet();
        var anchor = selectedIndices[0];
        for (var i = anchor; i < Items.Count; i++)
        {
            if (!selectedSet.Contains(Items[i].Id))
            {
                nextId = Items[i].Id;
                break;
            }
        }
        if (!nextId.HasValue)
        {
            for (var i = anchor - 1; i >= 0; i--)
            {
                if (!selectedSet.Contains(Items[i].Id))
                {
                    nextId = Items[i].Id;
                    break;
                }
            }
        }

        CancelPendingRefresh();
        _shelf.RemoveMany(ids);
        _selectionAnchorIndex = -1;
        ShowFeedback(ids.Count == 1 ? "Removed 1 reference" : $"Removed {ids.Count} references");
        Refresh(nextId);
        if (nextId.HasValue && SelectedItem is not null)
        {
            _selectionAnchorIndex = Items.IndexOf(SelectedItem);
        }
        else if (Items.Count == 0)
        {
            ShelfClearedOrEmptied?.Invoke(this, EventArgs.Empty);
        }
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
        SelectedItem = null;
        ShowFeedback("Shelf cleared");
        Refresh();
        ShelfClearedOrEmptied?.Invoke(this, EventArgs.Empty);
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
