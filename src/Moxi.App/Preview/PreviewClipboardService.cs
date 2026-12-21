#if DEBUG
using Moxi.App.ViewModels;
using Moxi.Core.Clipboard;

namespace Moxi.App.Preview;

/// <summary>
/// Isolated Debug-only fake clipboard service using strictly synthetic, non-sensitive sample data.
/// Never reads or modifies the user's real system clipboard. Compiled out of Release builds.
/// </summary>
public sealed class PreviewClipboardService : IClipboardService
{
    public event EventHandler<ClipboardCapture>? TextCaptured;

    public bool IsMonitoring { get; private set; }

    public bool IsPaused { get; private set; }

    public bool ShouldSucceedStart { get; set; } = true;

    public bool StartMonitoring()
    {
        if (!ShouldSucceedStart)
        {
            IsMonitoring = false;
            return false;
        }

        IsMonitoring = true;
        return true;
    }

    public void StopMonitoring()
    {
        IsMonitoring = false;
        IsPaused = false;
    }

    public void SetPaused(bool paused) => IsPaused = paused;

    public void CancelPendingCaptures()
    {
    }

    public void ClearSuppressionState()
    {
    }

    public bool TrySetText(string text) => true;

    public void SeedScenario(ClipboardViewModel vm, string scenario)
    {
        var now = DateTimeOffset.UtcNow;

        switch (scenario.Trim().ToLowerInvariant())
        {
            case "consent":
            case "disabled":
                break;

            case "empty":
                vm.EnableCommand.Execute(null);
                vm.ClearFeedback();
                break;

            case "paused":
                vm.EnableCommand.Execute(null);
                EmitSyntheticSamples(now);
                vm.TogglePauseCommand.Execute(null);
                break;

            case "search":
                vm.EnableCommand.Execute(null);
                EmitSyntheticSamples(now);
                vm.SearchQuery = "dotnet";
                vm.ClearFeedback();
                break;

            case "no-results":
                vm.EnableCommand.Execute(null);
                EmitSyntheticSamples(now);
                vm.SearchQuery = "nonexistent-term";
                vm.ClearFeedback();
                break;

            case "confirm-clear":
                vm.EnableCommand.Execute(null);
                EmitSyntheticSamples(now);
                vm.RequestClearCommand.Execute(null);
                vm.ClearFeedback();
                break;

            case "confirm-disable":
                vm.EnableCommand.Execute(null);
                EmitSyntheticSamples(now);
                vm.RequestDisableCommand.Execute(null);
                vm.ClearFeedback();
                break;

            case "registration-failure":
                ShouldSucceedStart = false;
                vm.EnableCommand.Execute(null);
                break;

            case "copied":
                vm.EnableCommand.Execute(null);
                EmitSyntheticSamples(now);
                vm.CopyEntryCommand.Execute(vm.Entries.FirstOrDefault());
                break;

            case "populated":
            default:
                vm.EnableCommand.Execute(null);
                EmitSyntheticSamples(now);
                var first = vm.Entries.LastOrDefault();
                if (first is not null)
                {
                    vm.TogglePinCommand.Execute(first);
                }

                vm.ClearFeedback();
                break;
        }
    }

    private void EmitSyntheticSamples(DateTimeOffset now)
    {
        TextCaptured?.Invoke(this, new("dotnet test Moxi.sln --configuration Release", now.AddMinutes(-12), false, true));
        TextCaptured?.Invoke(this, new("https://github.com/MohitXCode/moxi", now.AddMinutes(-4), false, true));
        TextCaptured?.Invoke(this, new("Design tokens:\n  Background: #050505\n  Accent: #8B9CFF", now.AddMinutes(-2), false, true));
        TextCaptured?.Invoke(this, new("Meeting notes — finalize accessibility checklist and keyboard focus ring styles before beta.", now.AddSeconds(-20), false, true));
    }

    public void Dispose()
    {
    }
}
#endif
