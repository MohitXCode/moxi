using System.IO;
using System.Text;

namespace Moxi.Platform.Windows.Privacy;

/// <summary>
/// Abstraction over native save-file dialogs and atomic UTF-8 file export.
/// </summary>
public interface IDataFileDialogService
{
    Task<string?> PromptSaveFileAsync(string defaultFileName, string filter, string title);

    Task WriteUtf8AtomicAsync(string destinationPath, string content, CancellationToken cancellationToken = default);
}

public sealed class WindowsFileDialogService : IDataFileDialogService
{
    public Task<string?> PromptSaveFileAsync(string defaultFileName, string filter, string title)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = defaultFileName,
            Filter = filter,
            Title = title,
            OverwritePrompt = true,
            AddExtension = true,
            ValidateNames = true,
        };

        var result = dialog.ShowDialog();
        return Task.FromResult(result == true ? dialog.FileName : null);
    }

    public async Task WriteUtf8AtomicAsync(string destinationPath, string content, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        ArgumentNullException.ThrowIfNull(content);

        var fullPath = Path.GetFullPath(destinationPath);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempPath = $"{fullPath}.{Guid.NewGuid():N}.tmp";
        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        try
        {
            await File.WriteAllTextAsync(tempPath, content, utf8NoBom, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(tempPath, fullPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch (IOException)
                {
                    // Best-effort temp cleanup.
                }
            }
        }
    }
}
