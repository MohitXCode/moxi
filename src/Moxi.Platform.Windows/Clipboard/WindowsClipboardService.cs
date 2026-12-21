using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Moxi.Core.Clipboard;

namespace Moxi.Platform.Windows.Clipboard;

/// <summary>
/// Event-driven Win32 clipboard listener using <c>AddClipboardFormatListener</c> / <c>WM_CLIPBOARDUPDATE</c>.
/// Monitoring is disabled by default and never reads existing clipboard contents on activation.
/// Respects Windows exclusion markers (<c>ExcludeClipboardContentFromMonitorProcessing</c>, <c>CanIncludeInHistory</c>).
/// </summary>
public sealed class WindowsClipboardService : IClipboardService
{
    private const string ExcludeMonitorFormat = "ExcludeClipboardContentFromMonitorProcessing";
    private const string CanIncludeInHistoryFormat = "CanIncludeInHistory";
    private const int MaxClipboardRetries = 3;
    private const int RetryDelayMs = 20;

    private HwndSource? _source;
    private IntPtr _windowHandle;
    private bool _listenerRegistered;
    private bool _isMonitoring;
    private bool _isPaused;
    private bool _disposed;

    // Feedback-loop guard when Moxi writes a selected history entry back to the system clipboard.
    private string? _suppressedText;
    private DateTimeOffset _suppressUntilUtc;

    public event EventHandler<ClipboardCapture>? TextCaptured;

    public bool IsMonitoring => _isMonitoring;

    public bool IsPaused => _isPaused;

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

        if (_isMonitoring)
        {
            RegisterListener();
        }
    }

    public void StartMonitoring()
    {
        if (_disposed || _isMonitoring)
        {
            return;
        }

        _isMonitoring = true;
        _isPaused = false;
        // Intentionally do NOT read existing clipboard contents on enable;
        // only future WM_CLIPBOARDUPDATE events are eligible for capture.
        RegisterListener();
    }

    public void StopMonitoring()
    {
        _isMonitoring = false;
        _isPaused = false;
        _suppressedText = null;
        UnregisterListener();
    }

    public void SetPaused(bool paused)
    {
        _isPaused = paused;
    }

    public bool TrySetText(string text)
    {
        if (_disposed || string.IsNullOrEmpty(text))
        {
            return false;
        }

        _suppressedText = text;
        _suppressUntilUtc = DateTimeOffset.UtcNow.AddSeconds(2);

        for (var attempt = 0; attempt < MaxClipboardRetries; attempt++)
        {
            try
            {
                System.Windows.Clipboard.SetText(text);
                return true;
            }
            catch (COMException)
            {
                if (attempt == MaxClipboardRetries - 1)
                {
                    return false;
                }

                Thread.Sleep(RetryDelayMs);
            }
        }

        return false;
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

    private void RegisterListener()
    {
        if (_listenerRegistered || _windowHandle == IntPtr.Zero)
        {
            return;
        }

        _listenerRegistered = NativeMethods.AddClipboardFormatListener(_windowHandle);
    }

    private void UnregisterListener()
    {
        if (!_listenerRegistered || _windowHandle == IntPtr.Zero)
        {
            return;
        }

        NativeMethods.RemoveClipboardFormatListener(_windowHandle);
        _listenerRegistered = false;
    }

    private void Detach()
    {
        UnregisterListener();
        if (_source is not null)
        {
            _source.RemoveHook(WndProc);
            _source = null;
        }

        _windowHandle = IntPtr.Zero;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_CLIPBOARDUPDATE && _isMonitoring && !_isPaused && !_disposed)
        {
            HandleClipboardUpdate();
        }

        return IntPtr.Zero;
    }

    private void HandleClipboardUpdate()
    {
        for (var attempt = 0; attempt < MaxClipboardRetries; attempt++)
        {
            try
            {
                var dataObject = System.Windows.Clipboard.GetDataObject();
                if (dataObject is null)
                {
                    return;
                }

                var isExcluded = dataObject.GetDataPresent(ExcludeMonitorFormat);
                var canIncludeInHistory = ReadCanIncludeInHistory(dataObject);

                if (isExcluded || !canIncludeInHistory)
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

                TextCaptured?.Invoke(
                    this,
                    new ClipboardCapture(text, DateTimeOffset.UtcNow, isExcluded, canIncludeInHistory));
                return;
            }
            catch (COMException)
            {
                if (attempt == MaxClipboardRetries - 1)
                {
                    return;
                }

                Thread.Sleep(RetryDelayMs);
            }
        }
    }

    private bool ShouldSuppressLoop(string text)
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

    private static bool ReadCanIncludeInHistory(System.Windows.IDataObject dataObject)
    {
        if (!dataObject.GetDataPresent(CanIncludeInHistoryFormat))
        {
            return true;
        }

        try
        {
            if (dataObject.GetData(CanIncludeInHistoryFormat) is System.IO.MemoryStream ms && ms.Length >= 4)
            {
                var buffer = new byte[4];
                ms.Position = 0;
                var read = ms.Read(buffer, 0, 4);
                if (read == 4)
                {
                    return BitConverter.ToInt32(buffer, 0) != 0;
                }
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or NotSupportedException)
        {
            // Treat unreadable history flag conservatively as excluded.
            return false;
        }

        return true;
    }
}
