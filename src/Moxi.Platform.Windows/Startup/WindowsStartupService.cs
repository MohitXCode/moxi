using System.IO;
using System.Security;
using Microsoft.Win32;
using Moxi.Core.Behavior;

namespace Moxi.Platform.Windows.Startup;

/// <summary>
/// Read result for a single per-user startup registry value, including its registry kind.
/// </summary>
public sealed record StartupRegistryEntry(object? Value, RegistryValueKind ValueKind);

/// <summary>
/// Abstraction over per-user startup registry operations for isolated testing without
/// touching the user's real Windows startup configuration.
/// </summary>
public interface IStartupRegistryStore
{
    StartupRegistryEntry? ReadRunValue(string name);

    void WriteRunStringValue(string name, string commandLine);

    void DeleteRunValue(string name);

    byte[]? ReadStartupApprovedBytes(string name);
}

internal sealed class WindowsRegistryStartupStore : IStartupRegistryStore
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupApprovedKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    public StartupRegistryEntry? ReadRunValue(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
        if (key is null)
        {
            return null;
        }

        var value = key.GetValue(name, defaultValue: null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (value is null)
        {
            return null;
        }

        return new StartupRegistryEntry(value, key.GetValueKind(name));
    }

    public void WriteRunStringValue(string name, string commandLine)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true)
            ?? throw new IOException("Windows startup registry key is unavailable.");
        key.SetValue(name, commandLine, RegistryValueKind.String);
    }

    public void DeleteRunValue(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
        key?.DeleteValue(name, throwOnMissingValue: false);
    }

    public byte[]? ReadStartupApprovedBytes(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(StartupApprovedKeyPath, writable: false);
        return key?.GetValue(name) as byte[];
    }
}

/// <summary>
/// Manages Moxi's opt-in per-user Windows startup entry under
/// <c>HKCU\Software\Microsoft\Windows\CurrentVersion\Run</c>.
/// Verifies ownership before replacing or deleting existing entries, respects
/// Windows <c>StartupApproved\Run</c> overrides, and refuses to register
/// temporary, Debug, host, or missing executable paths.
/// </summary>
public sealed class WindowsStartupService : IStartupService
{
    public const string ValueName = "Moxi";
    public const string StartupArg = "--startup";

    private readonly IStartupRegistryStore _registry;
    private readonly Func<string?> _executablePathProvider;
    private readonly Func<string, bool> _fileExists;

    public WindowsStartupService(
        Func<string?>? executablePathProvider = null,
        IStartupRegistryStore? registryStore = null,
        Func<string, bool>? fileExists = null)
    {
        _executablePathProvider = executablePathProvider ?? (() => Environment.ProcessPath);
        _registry = registryStore ?? new WindowsRegistryStartupStore();
        _fileExists = fileExists ?? File.Exists;
    }

    public bool IsSafeExecutablePath(string? path, out string? reason)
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

        var fileName = Path.GetFileName(fullPath);
        if (!string.Equals(fileName, "Moxi.exe", StringComparison.OrdinalIgnoreCase))
        {
            reason = $"Only Moxi.exe can be registered for startup (found {fileName}).";
            return false;
        }

        if (!_fileExists(fullPath))
        {
            reason = "Moxi executable could not be found at its current path.";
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

    /// <summary>
    /// Establishes conservative ownership: matches the canonical <paramref name="expectedExecutablePath"/>
    /// (case-insensitive) and exact <c>--startup</c> argument. Unknown <c>Moxi.exe</c> copies at
    /// unrelated paths are conservatively treated as ambiguous and left untouched.
    /// </summary>
    public static bool IsOwnedByMoxi(StartupRegistryEntry entry, string? expectedExecutablePath, out string? registeredExecutable)
    {
        registeredExecutable = null;
        if (string.IsNullOrWhiteSpace(expectedExecutablePath))
        {
            return false;
        }

        if (entry.ValueKind is not (RegistryValueKind.String or RegistryValueKind.ExpandString))
        {
            return false;
        }

        if (entry.Value is not string raw || string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        string exePart;
        string argsPart;

        if (trimmed.StartsWith('"'))
        {
            var closeQuote = trimmed.IndexOf('"', 1);
            if (closeQuote <= 1)
            {
                return false;
            }

            exePart = trimmed[1..closeQuote];
            argsPart = trimmed[(closeQuote + 1)..].Trim();
        }
        else
        {
            var space = trimmed.IndexOf(' ');
            if (space < 0)
            {
                exePart = trimmed;
                argsPart = string.Empty;
            }
            else
            {
                exePart = trimmed[..space];
                argsPart = trimmed[(space + 1)..].Trim();
            }
        }

        string canonicalRegistered;
        string canonicalExpected;
        try
        {
            canonicalRegistered = Path.GetFullPath(exePart);
            canonicalExpected = Path.GetFullPath(expectedExecutablePath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }

        if (!string.Equals(canonicalRegistered, canonicalExpected, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Owned entries must use exactly Moxi's documented startup argument (or no args).
        if (!string.IsNullOrEmpty(argsPart)
            && !string.Equals(argsPart, StartupArg, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        registeredExecutable = canonicalRegistered;
        return true;
    }

    public static string BuildCommandLine(string executablePath) =>
        $"\"{executablePath}\" {StartupArg}";

    public StartupRegistrationResult GetState()
    {
        try
        {
            var entry = _registry.ReadRunValue(ValueName);
            if (entry is null)
            {
                return new StartupRegistrationResult(true, StartupRegistrationState.Disabled, "Startup registration is off.");
            }

            var currentExe = _executablePathProvider();
            if (!IsOwnedByMoxi(entry, currentExe, out _))
            {
                return new StartupRegistrationResult(
                    false,
                    StartupRegistrationState.OwnershipConflict,
                    "Another application or different installation uses the 'Moxi' startup entry. Moxi left it unchanged.");
            }

            if (IsDisabledByUserInStartupApproved())
            {
                return new StartupRegistrationResult(
                    true,
                    StartupRegistrationState.DisabledByUser,
                    "Disabled in Windows Startup Apps. Moxi will not override your Windows setting.");
            }

            if (!IsSafeExecutablePath(currentExe, out var reason))
            {
                return new StartupRegistrationResult(false, StartupRegistrationState.MissingExecutable, reason ?? "Executable is missing.");
            }

            var expected = BuildCommandLine(Path.GetFullPath(currentExe!));
            if (entry.Value is not string raw || !string.Equals(raw.Trim(), expected, StringComparison.OrdinalIgnoreCase))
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
        try
        {
            var existing = _registry.ReadRunValue(ValueName);
            var exePath = _executablePathProvider();
            if (existing is not null && !IsOwnedByMoxi(existing, exePath, out _))
            {
                return new StartupRegistrationResult(
                    false,
                    StartupRegistrationState.OwnershipConflict,
                    "An unrelated or ambiguous 'Moxi' startup entry already exists. Moxi left it unchanged.");
            }

            if (!enabled)
            {
                if (existing is not null)
                {
                    _registry.DeleteRunValue(ValueName);
                }

                return new StartupRegistrationResult(true, StartupRegistrationState.Disabled, "Startup registration removed.");
            }

            if (IsDisabledByUserInStartupApproved())
            {
                return new StartupRegistrationResult(
                    false,
                    StartupRegistrationState.DisabledByUser,
                    "Moxi is disabled in Windows Startup Apps. Re-enable it in Windows Settings first.");
            }

            if (!IsSafeExecutablePath(exePath, out var reason))
            {
                return new StartupRegistrationResult(
                    false,
                    StartupRegistrationState.MissingExecutable,
                    reason ?? "Executable path cannot be registered.");
            }

            var command = BuildCommandLine(Path.GetFullPath(exePath!));
            _registry.WriteRunStringValue(ValueName, command);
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

    private bool IsDisabledByUserInStartupApproved()
    {
        try
        {
            var bytes = _registry.ReadStartupApprovedBytes(ValueName);
            if (bytes is { Length: > 0 })
            {
                // Odd first byte (e.g. 0x03) indicates Windows user-disabled startup entry; 0x02 is enabled.
                return (bytes[0] & 0x01) == 0x01;
            }
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            // Conservative: unreadable approval state must not cause Moxi to override a user choice.
            return true;
        }

        return false;
    }
}
