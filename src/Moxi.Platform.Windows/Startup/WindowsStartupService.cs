using System.IO;
using System.Security;
using Microsoft.Win32;
using Moxi.Core.Behavior;

namespace Moxi.Platform.Windows.Startup;

/// <summary>
/// Manages Moxi's opt-in per-user Windows startup entry under
/// <c>HKCU\Software\Microsoft\Windows\CurrentVersion\Run</c>.
/// Requires no admin privileges, never touches other apps' entries, respects
/// Windows <c>StartupApproved\Run</c> user overrides, and refuses to register
/// temporary, Debug, or missing executable paths.
/// </summary>
public sealed class WindowsStartupService : IStartupService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupApprovedKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string ValueName = "Moxi";
    private const string StartupArg = "--startup";

    private readonly Func<string?> _executablePathProvider;

    public WindowsStartupService(Func<string?>? executablePathProvider = null)
    {
        _executablePathProvider = executablePathProvider ?? (() => Environment.ProcessPath);
    }

    public static bool IsSafeExecutablePath(string? path, out string? reason)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            reason = "Executable path is unavailable.";
            return false;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            reason = "Executable path is invalid.";
            return false;
        }

        if (!File.Exists(fullPath))
        {
            reason = "Moxi executable could not be found at its current path.";
            return false;
        }

        if (!string.Equals(Path.GetExtension(fullPath), ".exe", StringComparison.OrdinalIgnoreCase))
        {
            reason = "Startup registration requires a valid .exe executable.";
            return false;
        }

        var normalized = fullPath.Replace('/', '\\');
        if (normalized.Contains(@"\bin\Debug\", StringComparison.OrdinalIgnoreCase))
        {
            reason = "Debug builds are not registered for Windows startup.";
            return false;
        }

        var tempRoot = Path.GetFullPath(Path.GetTempPath()).TrimEnd('\\') + "\\";
        if (normalized.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase))
        {
            reason = "Temporary folders are not eligible for Windows startup registration.";
            return false;
        }

        reason = null;
        return true;
    }

    public static string BuildCommandLine(string executablePath) =>
        $"\"{executablePath}\" {StartupArg}";

    public StartupRegistrationResult GetState()
    {
        try
        {
            using var runKey = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            var existingValue = runKey?.GetValue(ValueName) as string;
            if (string.IsNullOrWhiteSpace(existingValue))
            {
                return new StartupRegistrationResult(true, StartupRegistrationState.Disabled, "Startup registration is off.");
            }

            if (IsDisabledByUserInStartupApproved())
            {
                return new StartupRegistrationResult(
                    true,
                    StartupRegistrationState.DisabledByUser,
                    "Disabled in Windows Startup Apps. Moxi will not override your Windows setting.");
            }

            var currentExe = _executablePathProvider();
            if (!IsSafeExecutablePath(currentExe, out var reason))
            {
                return new StartupRegistrationResult(false, StartupRegistrationState.MissingExecutable, reason ?? "Executable is missing.");
            }

            var expected = BuildCommandLine(Path.GetFullPath(currentExe!));
            if (!string.Equals(existingValue.Trim(), expected, StringComparison.OrdinalIgnoreCase))
            {
                return new StartupRegistrationResult(
                    true,
                    StartupRegistrationState.Stale,
                    "Startup registration points to a different or relocated Moxi path.");
            }

            return new StartupRegistrationResult(true, StartupRegistrationState.Enabled, "Moxi is registered to start when you sign in.");
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            return new StartupRegistrationResult(
                false,
                StartupRegistrationState.Unavailable,
                "Could not read Windows startup settings.");
        }
    }

    public StartupRegistrationResult SetEnabled(bool enabled)
    {
        if (!enabled)
        {
            return RemoveRegistration();
        }

        if (IsDisabledByUserInStartupApproved())
        {
            return new StartupRegistrationResult(
                false,
                StartupRegistrationState.DisabledByUser,
                "Moxi is disabled in Windows Startup Apps. Re-enable it in Windows Settings first.");
        }

        var exePath = _executablePathProvider();
        if (!IsSafeExecutablePath(exePath, out var reason))
        {
            return new StartupRegistrationResult(
                false,
                StartupRegistrationState.MissingExecutable,
                reason ?? "Executable path cannot be registered.");
        }

        var command = BuildCommandLine(Path.GetFullPath(exePath!));
        try
        {
            using var runKey = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (runKey is null)
            {
                return new StartupRegistrationResult(
                    false,
                    StartupRegistrationState.Unavailable,
                    "Windows startup registry key is unavailable.");
            }

            runKey.SetValue(ValueName, command, RegistryValueKind.String);
            return new StartupRegistrationResult(true, StartupRegistrationState.Enabled, "Moxi will start when you sign in to Windows.");
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            return new StartupRegistrationResult(
                false,
                StartupRegistrationState.Unavailable,
                "Could not update Windows startup registration.");
        }
    }

    private static StartupRegistrationResult RemoveRegistration()
    {
        try
        {
            using var runKey = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (runKey is not null && runKey.GetValue(ValueName) is not null)
            {
                runKey.DeleteValue(ValueName, throwOnMissingValue: false);
            }

            return new StartupRegistrationResult(true, StartupRegistrationState.Disabled, "Startup registration removed.");
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            return new StartupRegistrationResult(
                false,
                StartupRegistrationState.Unavailable,
                "Could not remove Windows startup registration.");
        }
    }

    private static bool IsDisabledByUserInStartupApproved()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(StartupApprovedKeyPath, writable: false);
            if (key?.GetValue(ValueName) is byte[] bytes && bytes.Length > 0)
            {
                // Odd first byte (e.g. 0x03) indicates Windows user-disabled startup entry; 0x02 is enabled.
                return (bytes[0] & 0x01) == 0x01;
            }
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            // Treat unreadable approval state conservatively as not overriding.
        }

        return false;
    }
}
