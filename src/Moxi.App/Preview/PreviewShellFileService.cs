#if DEBUG
using Moxi.App.ViewModels;
using Moxi.Core.Shelf;

namespace Moxi.App.Preview;

/// <summary>
/// Isolated Debug-only fake shell file service using strictly synthetic paths.
/// Compiled out of Release builds so no preview data ever ships in production.
/// </summary>
public sealed class PreviewShellFileService : IShellFileService
{
    public ShellPathMetadata? InspectPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || FileShelf.IsUncOrDevicePath(path))
        {
            return null;
        }

        var name = System.IO.Path.GetFileName(path.TrimEnd('\\', '/'));
        var isDir = path.EndsWith('\\') || !System.IO.Path.HasExtension(name);
        var isMissing = name.Contains("missing", StringComparison.OrdinalIgnoreCase);

        long? size = isDir || isMissing ? null : name.ToLowerInvariant() switch
        {
            var n when n.EndsWith(".pdf", StringComparison.Ordinal) => 2 * 1024 * 1024,
            var n when n.EndsWith(".png", StringComparison.Ordinal) => 4 * 1024 * 1024 + 240 * 1024,
            var n when n.EndsWith(".zip", StringComparison.Ordinal) => 18 * 1024 * 1024,
            _ => 84 * 1024,
        };

        return new ShellPathMetadata(
            path,
            name,
            isDir ? string.Empty : System.IO.Path.GetExtension(name),
            isDir,
            size,
            isMissing ? ShelfItemStatus.Unavailable : ShelfItemStatus.Available);
    }

    public bool RevealInExplorer(string fullPath) => true;

    public static void SeedScenario(ShelfViewModel vm, string scenario)
    {
        switch (scenario.Trim().ToLowerInvariant())
        {
            case "empty":
                vm.ClearFeedback();
                break;

            case "drop-target":
                vm.IsDropTargetActive = true;
                vm.ClearFeedback();
                break;

            case "single":
                vm.AddPaths([@"C:\Preview\Project brief.pdf"]);
                break;

            case "missing":
                vm.AddPaths(
                [
                    @"C:\Preview\Project brief.pdf",
                    @"C:\Preview\Old archive (missing).zip",
                ]);
                vm.ClearFeedback();
                break;

            case "selected":
                vm.AddPaths(
                [
                    @"C:\Preview\Project brief.pdf",
                    @"C:\Preview\Design concept.png",
                    @"C:\Preview\Project assets\",
                ]);
                vm.Items[0].IsSelected = true;
                vm.Items[1].IsSelected = true;
                vm.ClearFeedback();
                break;

            case "long-names":
                vm.AddPaths(
                [
                    @"C:\Preview\Quarterly_Product_Architecture_Review_Presentation_Final_v2_Annotated.pdf",
                    @"C:\Preview\Screenshot_2026-12-21_Multi_Monitor_DPI_Validation_Capture.png",
                ]);
                vm.ClearFeedback();
                break;

            case "full":
                vm.AddPaths(Enumerable.Range(1, 12).Select(i => $@"C:\Preview\Document_{i:00}.pdf"));
                vm.ShowFeedback("Shelf full (12/12)");
                break;

            case "confirm-clear":
                vm.AddPaths(
                [
                    @"C:\Preview\Project brief.pdf",
                    @"C:\Preview\Design concept.png",
                    @"C:\Preview\Project assets\",
                ]);
                vm.RequestClearCommand.Execute(null);
                vm.ClearFeedback();
                break;

            case "populated":
            default:
                vm.AddPaths(
                [
                    @"C:\Preview\Project brief.pdf",
                    @"C:\Preview\Design concept.png",
                    @"C:\Preview\Project assets\",
                ]);
                vm.ClearFeedback();
                break;
        }
    }
}
#endif
