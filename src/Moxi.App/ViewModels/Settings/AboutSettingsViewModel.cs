using System.Diagnostics;
using System.Reflection;
using CommunityToolkit.Mvvm.Input;

namespace Moxi.App.ViewModels.Settings;

/// <summary>
/// Metadata and user-initiated external links for the Settings About page.
/// </summary>
public sealed partial class AboutSettingsViewModel
{
    public const string RepositoryUrl = "https://github.com/MohitXCode/moxi";
    public const string IssuesUrl = "https://github.com/MohitXCode/moxi/issues";
    public const string SecurityUrl = "https://github.com/MohitXCode/moxi/blob/main/SECURITY.md";
    public const string ChangelogUrl = "https://github.com/MohitXCode/moxi/blob/main/CHANGELOG.md";
    public const string DocsUrl = "https://github.com/MohitXCode/moxi/tree/main/docs";
    public const string LicenseUrl = "https://github.com/MohitXCode/moxi/blob/main/LICENSE";
    public const string PrivacyPolicyUrl = "https://github.com/MohitXCode/moxi/blob/main/PRIVACY.md";
    public const string NoticesUrl = "https://github.com/MohitXCode/moxi/blob/main/THIRD_PARTY_NOTICES.md";

    public string ProductName { get; } = "Moxi";

    public string Tagline { get; } = "Your desktop, simplified.";

    public string VersionText { get; } = ReadAppVersion();

    public string DevelopmentStatus { get; } = "Pre-Alpha";

    public string Description { get; } =
        "A lightweight, open-source dynamic notch for Windows with local-first tools, zero telemetry, and no cloud accounts.";

    public string LicenseText { get; } = "MIT License";

    [RelayCommand]
    private static void OpenUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch
        {
            // Browser launch failed; ignore gracefully.
        }
    }

    private static string ReadAppVersion()
    {
        var assembly = typeof(AboutSettingsViewModel).Assembly;
        var info = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            var plusIndex = info.IndexOf('+', StringComparison.Ordinal);
            return plusIndex > 0 ? info[..plusIndex] : info;
        }

        return assembly.GetName().Version?.ToString(3) ?? "0.1.0-dev";
    }
}
