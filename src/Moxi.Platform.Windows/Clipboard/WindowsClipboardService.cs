using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Moxi.Core.Clipboard;

namespace Moxi.Platform.Windows.Clipboard;

/// <summary>
/// Event-driven Win32 clipboard listener using <c>AddClipboardFormatListener</c> / <c>WM_CLIPBOARDUPDATE</c>.
/// Monitoring is disabled by default, never reads existing clipboard contents on activation,
/// uses non-blocking bounded async retries on contention, and evaluates privacy markers conservatively.
/// </summary>
public sealed class WindowsClipboardService : IClipboardService
{
    private const string ExcludeMonitorFormat = "ExcludeClipboardContentFromMonitorProcessing";
    private const string CanIncludeInHistoryFormat = "CanIncludeInHistory";
    private const int MaxClipboardRetries = 3;
    private const int RetryDelayMs = 25;

    private readonly Lock _gate = new();
    private readonly Func<IntPtr, bool> _addListener;
    private readonly Func<IntPtr, bool> _removeListener;
    private HwndSource? _source;
    private IntPtr _windowHandle;
    private bool _listenerRegistered;
    private bool _isMonitoring;
    private bool _isPaused;
    private bool _disposed;

    public WindowsClipboardService()
        : this(NativeMethods.AddClipboardFormatListener, NativeMethods.RemoveClipboardFormatListener)
    {
    }

    public WindowsClipboardService(Func<IntPtr, bool> addListener, Func<IntPtr, bool> removeListener)
    {
        ArgumentNullException.ThrowIfNull(addListener);
        ArgumentNullException.ThrowIfNull(removeListener);
        _addListener = addListener;
        _removeListener = removeListener;
    }

    private CancellationTokenSource? _retryCts;
    private long _updateVersion;

    // Feedback-loop guard when Moxi writes a selected history entry back to the system clipboard.
    private string? _suppressedText;
    private DateTimeOffset _suppressUntilUtc;

    public event EventHandler<ClipboardCapture>? TextCaptured;

    public bool IsMonitoring => _isMonitoring && _listenerRegistered;

    public bool IsPaused => _isPaused;

    internal void AttachHandleForTesting(IntPtr handle) => _windowHandle = handle;

    public void Attach(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        Detach();
        _windowHandle = handle;
        _source = HwndSource.FromHwnd(handle);
        _source?.AddHook(WndProc);
    }

    public bool StartMonitoring()
    {
        if (_disposed)
        {
            return false;
        }

        if (_listenerRegistered)
        {
            _isMonitoring = true;
            _isPaused = false;
            return true;
        }

        if (_windowHandle == IntPtr.Zero)
        {
            _isMonitoring = false;
            return false;
        }

        // Intentionally do NOT read existing clipboard contents on enable;
        // only future WM_CLIPBOARDUPDATE events are eligible for capture.
        _listenerRegistered = _addListener(_windowHandle);
        _isMonitoring = _listenerRegistered;
        _isPaused = false;
        return _listenerRegistered;
    }

    public void StopMonitoring()
    {
        CancelPendingCaptures();
        _isMonitoring = false;
        _isPaused = false;
        ClearSuppressionState();
        UnregisterListener();
    }

    public void SetPaused(bool paused)
    {
        _isPaused = paused;
        if (paused)
        {
            CancelPendingCaptures();
        }
    }

    public void CancelPendingCaptures() => CancelPendingRetry();

    public void ClearSuppressionState()
    {
        lock (_gate)
        {
            _suppressedText = null;
            _suppressUntilUtc = DateTimeOffset.MinValue;
        }
    }

    public bool TrySetText(string text)
    {
        if (_disposed || string.IsNullOrEmpty(text))
        {
            return false;
        }

        lock (_gate)
        {
            _suppressedText = text;
            _suppressUntilUtc = DateTimeOffset.UtcNow.AddSeconds(2);
        }

        try
        {
            System.Windows.Clipboard.SetText(text);
            return true;
        }
        catch (COMException)
        {
            ClearSuppressionState();
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        StopMonitoring();
        Detach();
    }

    private void UnregisterListener()
    {
        if (!_listenerRegistered || _windowHandle == IntPtr.Zero)
        {
            return;
        }

        // Keep _listenerRegistered true if removal fails so re-enabling cannot register a duplicate listener.
        // Logical monitoring is already disabled via _isMonitoring = false.
        if (_removeListener(_windowHandle))
        {
            _listenerRegistered = false;
        }
    }

    private void Detach()
    {
        UnregisterListener();
        if (_source is not null)
        {
            _source.RemoveHook(WndProc);
            _source = null;
        }

        if (!_listenerRegistered)
        {
            _windowHandle = IntPtr.Zero;
        }
    }

    private void CancelPendingRetry()
    {
        Interlocked.Increment(ref _updateVersion);
        lock (_gate)
        {
            _retryCts?.Cancel();
            _retryCts?.Dispose();
            _retryCts = null;
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_CLIPBOARDUPDATE && _isMonitoring && !_isPaused && !_disposed)
        {
            var version = Interlocked.Increment(ref _updateVersion);
            CancellationToken token;
            lock (_gate)
            {
                _retryCts?.Cancel();
                _retryCts?.Dispose();
                _retryCts = new CancellationTokenSource();
                token = _retryCts.Token;
            }

            _ = HandleClipboardUpdateAsync(version, token);
        }

        return IntPtr.Zero;
    }

    private async Task HandleClipboardUpdateAsync(long version, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < MaxClipboardRetries; attempt++)
        {
            if (_disposed || !_isMonitoring || _isPaused || cancellationToken.IsCancellationRequested || version != Interlocked.Read(ref _updateVersion))
            {
                return;
            }

            var retryNeeded = false;
            try
            {
                var dataObject = System.Windows.Clipboard.GetDataObject();
                if (dataObject is null)
                {
                    return;
                }

                // Check exclusion markers BEFORE retrieving UnicodeText.
                if (dataObject.GetDataPresent(ExcludeMonitorFormat))
                {
                    return;
                }

                var hasHistoryMarker = dataObject.GetDataPresent(CanIncludeInHistoryFormat);
                object? historyMarkerData = null;
                if (hasHistoryMarker)
                {
                    try
                    {
                        historyMarkerData = dataObject.GetData(CanIncludeInHistoryFormat);
                    }
                    catch (Exception ex) when (ex is COMException or InvalidOperationException or NotSupportedException)
                    {
                        return;
                    }
                }

                if (!ClipboardContentPolicy.EvaluateCanIncludeInHistory(hasHistoryMarker, historyMarkerData))
                {
                    return;
                }

                if (!dataObject.GetDataPresent(System.Windows.DataFormats.UnicodeText))
                {
                    return;
                }

                if (dataObject.GetData(System.Windows.DataFormats.UnicodeText) is not string text)
                {
                    return;
                }

                if (ShouldSuppressLoop(text))
                {
                    return;
                }

                if (_disposed || !_isMonitoring || _isPaused || version != Interlocked.Read(ref _updateVersion))
                {
                    return;
                }

                TextCaptured?.Invoke(
                    this,
                    new ClipboardCapture(text, DateTimeOffset.UtcNow, IsExcludedBySource: false, CanIncludeInHistory: true));
                return;
            }
            catch (COMException)
            {
                retryNeeded = attempt < MaxClipboardRetries - 1;
            }
            catch (Exception ex) when (ex is InvalidOperationException or ThreadStateException)
            {
                // Dispatcher or STA apartment is shutting down; abort cleanly.
                return;
            }

            if (!retryNeeded)
            {
                return;
            }

            try
            {
                await Task.Delay(RetryDelayMs, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private bool ShouldSuppressLoop(string text)
    {
        lock (_gate)
        {
            if (_suppressedText is null)
            {
                return false;
            }

            if (DateTimeOffset.UtcNow > _suppressUntilUtc)
            {
                _suppressedText = null;
                return false;
            }

            if (string.Equals(_suppressedText, text, StringComparison.Ordinal))
            {
                _suppressedText = null;
                return true;
            }

            return false;
        }
    }
}
