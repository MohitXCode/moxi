using System.IO;
using Moxi.Core.Platform;

namespace Moxi.Platform.Windows;

/// <summary>
/// Resolves per-user local configuration paths under <c>%LOCALAPPDATA%\Moxi</c>.
/// </summary>
public sealed class WindowsAppPaths : IAppPaths
{
    public WindowsAppPaths()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        ConfigDirectory = Path.Combine(localAppData, "Moxi");
        SettingsFilePath = Path.Combine(ConfigDirectory, "settings.json");
    }

    public string ConfigDirectory { get; }

    public string SettingsFilePath { get; }
}
