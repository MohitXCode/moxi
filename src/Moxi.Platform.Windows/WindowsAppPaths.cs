using System.IO;
using System.Security.Cryptography;
using System.Text;
using Moxi.Core.Platform;

namespace Moxi.Platform.Windows;

/// <summary>
/// Resolves per-user local configuration paths under <c>%LOCALAPPDATA%\Moxi</c>,
/// or a strictly validated temporary sandbox directory when <c>MOXI_SANDBOX_PROFILE</c> is specified.
/// </summary>
public sealed class WindowsAppPaths : IAppPaths
{
    public const string SandboxEnvVar = "MOXI_SANDBOX_PROFILE";
    private const string DefaultMutexName = @"Local\Moxi.DesktopNotch.SingleInstance";

    public WindowsAppPaths()
        : this(sandboxProfileName: null, baseTempDirectory: null)
    {
    }

    internal WindowsAppPaths(string? sandboxProfileName, string? baseTempDirectory = null)
    {
        var requestedSandbox = sandboxProfileName ?? Environment.GetEnvironmentVariable(SandboxEnvVar);
        if (requestedSandbox is not null)
        {
            var sanitized = ValidateSandboxName(requestedSandbox);
            var tempRoot = Path.GetFullPath(string.IsNullOrWhiteSpace(baseTempDirectory) ? Path.GetTempPath() : baseTempDirectory);
            var sandboxRoot = Path.Combine(tempRoot, "MoxiSandbox");
            var profileDir = Path.Combine(sandboxRoot, sanitized);

            EnsureNoReparsePoint(tempRoot);
            EnsureNoReparsePoint(sandboxRoot);
            EnsureNoReparsePoint(profileDir);

            ConfigDirectory = profileDir;
            SettingsFilePath = Path.Combine(ConfigDirectory, "settings.json");
            IsSandboxed = true;
            SingleInstanceMutexName = ComputeSandboxMutexName(ConfigDirectory);
            return;
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        ConfigDirectory = Path.Combine(localAppData, "Moxi");
        SettingsFilePath = Path.Combine(ConfigDirectory, "settings.json");
        IsSandboxed = false;
        SingleInstanceMutexName = DefaultMutexName;
    }

    public string ConfigDirectory { get; }

    public string SettingsFilePath { get; }

    public bool IsSandboxed { get; }

    internal string SingleInstanceMutexName { get; }

    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    internal static string ValidateSandboxName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 32 || ReservedDeviceNames.Contains(name))
        {
            throw new InvalidOperationException($"Invalid {SandboxEnvVar} identifier.");
        }

        for (var i = 0; i < name.Length; i++)
        {
            var ch = name[i];
            var isValid = (ch is >= 'a' and <= 'z')
                || (ch is >= 'A' and <= 'Z')
                || (ch is >= '0' and <= '9')
                || ch is '-' or '_';
            if (!isValid)
            {
                throw new InvalidOperationException($"Invalid {SandboxEnvVar} identifier.");
            }
        }

        return name;
    }

    private static void EnsureNoReparsePoint(string path)
    {
        if (!Directory.Exists(path) && !File.Exists(path))
        {
            return;
        }

        var attrs = File.GetAttributes(path);
        if ((attrs & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidOperationException("Reparse-point redirection is not permitted for sandbox profiles.");
        }
    }

    private static string ComputeSandboxMutexName(string configDirectory)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(configDirectory.ToUpperInvariant()));
        var hex = Convert.ToHexString(hash.AsSpan(0, 8));
        return $@"Local\Moxi.DesktopNotch.Sandbox.{hex}";
    }
}
