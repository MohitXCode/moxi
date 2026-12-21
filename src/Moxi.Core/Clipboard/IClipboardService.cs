namespace Moxi.Core.Clipboard;

/// <summary>
/// Event-driven clipboard payload delivered when monitoring is explicitly enabled and unpaused.
/// </summary>
public sealed record ClipboardCapture(
    string Text,
    DateTimeOffset CapturedAtUtc,
    bool IsExcludedBySource,
    bool CanIncludeInHistory);

/// <summary>
/// Platform-agnostic abstraction for opt-in clipboard monitoring and copy-back operations.
/// </summary>
public interface IClipboardService : IDisposable
{
    event EventHandler<ClipboardCapture>? TextCaptured;

    bool IsMonitoring { get; }

    bool IsPaused { get; }

    /// <summary>
    /// Attempts to register clipboard monitoring and returns <c>true</c> only if listener
    /// registration actually succeeded.
    /// </summary>
    bool StartMonitoring();

    void StopMonitoring();

    void SetPaused(bool paused);

    /// <summary>
    /// Cancels any in-flight clipboard capture retries without changing the monitoring state.
    /// </summary>
    void CancelPendingCaptures();

    /// <summary>
    /// Clears any retained suppression state used for copy-back feedback-loop prevention.
    /// </summary>
    void ClearSuppressionState();

    /// <summary>
    /// Writes plain text to the system clipboard while suppressing self-triggered capture loops.
    /// </summary>
    bool TrySetText(string text);
}
