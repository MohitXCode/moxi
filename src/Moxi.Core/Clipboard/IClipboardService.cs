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

    void StartMonitoring();

    void StopMonitoring();

    void SetPaused(bool paused);

    /// <summary>
    /// Writes plain text to the system clipboard while suppressing self-triggered capture loops.
    /// </summary>
    bool TrySetText(string text);
}
