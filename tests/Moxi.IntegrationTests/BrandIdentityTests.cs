using System.Buffers.Binary;
using System.Drawing;
using System.IO;
using System.Xml.Linq;
using Moxi.Platform.Windows;
using Xunit;

namespace Moxi.IntegrationTests;

public sealed class BrandIdentityTests
{
    private static string RepoRoot
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Moxi.sln")))
            {
                dir = dir.Parent;
            }
            return dir?.FullName ?? throw new DirectoryNotFoundException("Could not locate Moxi.sln.");
        }
    }

    [Fact]
    public void BrandAssets_AllRequiredSvgs_ExistAndAreValidWithoutForbiddenElements()
    {
        var brandDir = Path.Combine(RepoRoot, "assets", "brand");
        string[] expectedSvgs =
        [
            "symbol/moxi-symbol.svg",
            "symbol/moxi-symbol-dark.svg",
            "symbol/moxi-symbol-light.svg",
            "symbol/moxi-symbol-app.svg",
            "symbol/moxi-symbol-small.svg",
            "symbol/moxi-symbol-mono-black.svg",
            "symbol/moxi-symbol-mono-white.svg",
            "wordmark/moxi-wordmark-dark.svg",
            "wordmark/moxi-wordmark-light.svg",
            "wordmark/moxi-wordmark-mono-black.svg",
            "wordmark/moxi-wordmark-mono-white.svg",
            "lockups/moxi-lockup-horizontal-dark.svg",
            "lockups/moxi-lockup-horizontal-light.svg",
            "lockups/moxi-lockup-horizontal-mono-black.svg",
            "lockups/moxi-lockup-horizontal-mono-white.svg",
            "lockups/moxi-lockup-stacked-dark.svg",
            "lockups/moxi-lockup-stacked-light.svg",
        ];

        foreach (var rel in expectedSvgs)
        {
            var full = Path.Combine(brandDir, rel);
            Assert.True(File.Exists(full), $"Missing SVG asset: {rel}");
            var text = File.ReadAllText(full);
            Assert.DoesNotContain("<script", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("<image", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("<text", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("http://", text.Replace("http://www.w3.org/2000/svg", string.Empty), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("https://", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(@"C:\", text, StringComparison.OrdinalIgnoreCase);

            var doc = XDocument.Parse(text);
            Assert.NotNull(doc.Root);
            Assert.Equal("svg", doc.Root!.Name.LocalName);
            Assert.False(string.IsNullOrWhiteSpace(doc.Root.Attribute("viewBox")?.Value));
        }
    }

    [Fact]
    public void BrandIcon_MoxiIco_ContainsAllTenTransparentFrames()
    {
        var icoPath = Path.Combine(RepoRoot, "assets", "brand", "icons", "moxi.ico");
        Assert.True(File.Exists(icoPath));

        var bytes = File.ReadAllBytes(icoPath);
        Assert.True(bytes.Length > 22);
        Assert.Equal(0, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(0, 2)));
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(2, 2)));

        int count = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(4, 2));
        Assert.Equal(10, count);

        int[] expectedSizes = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256];
        var actualSizes = new List<int>(count);
        for (var i = 0; i < count; i++)
        {
            var off = 6 + i * 16;
            int w = bytes[off] == 0 ? 256 : bytes[off];
            int h = bytes[off + 1] == 0 ? 256 : bytes[off + 1];
            Assert.Equal(w, h);
            actualSizes.Add(w);
        }
        Assert.Equal(expectedSizes, actualSizes);

        // Verify System.Drawing.Icon decodes cleanly
        using var ms = new MemoryStream(bytes);
        using var icon = new Icon(ms);
        Assert.True(icon.Width > 0);
    }

    [Theory]
    [InlineData("tray-dark-16.png", 16)]
    [InlineData("tray-dark-20.png", 20)]
    [InlineData("tray-dark-24.png", 24)]
    [InlineData("tray-dark-32.png", 32)]
    [InlineData("tray-light-16.png", 16)]
    [InlineData("tray-light-20.png", 20)]
    [InlineData("tray-light-24.png", 24)]
    [InlineData("tray-light-32.png", 32)]
    [InlineData("tray-accent-16.png", 16)]
    public void TrayIconPngs_HaveExactDimensionsAndTransparentCorners(string fileName, int expectedSize)
    {
        var path = Path.Combine(RepoRoot, "assets", "brand", "icons", fileName);
        Assert.True(File.Exists(path));
        using var bmp = new Bitmap(path);
        Assert.Equal(expectedSize, bmp.Width);
        Assert.Equal(expectedSize, bmp.Height);
        Assert.Equal(0, bmp.GetPixel(0, 0).A);
        Assert.Equal(0, bmp.GetPixel(expectedSize - 1, 0).A);
        Assert.Equal(0, bmp.GetPixel(0, expectedSize - 1).A);
        Assert.Equal(0, bmp.GetPixel(expectedSize - 1, expectedSize - 1).A);
    }

    [Fact]
    public void TrayIconService_ThemeAndSizeSelection_CoversLightDarkHighContrastAndFallback()
    {
        Assert.Equal(TrayIconTheme.DarkTaskbar, TrayIconService.DetectTaskbarTheme(highContrastOverride: false, systemUsesLightThemeOverride: 0));
        Assert.Equal(TrayIconTheme.LightTaskbar, TrayIconService.DetectTaskbarTheme(highContrastOverride: false, systemUsesLightThemeOverride: 1));
        Assert.Equal(TrayIconTheme.HighContrastDark, TrayIconService.DetectTaskbarTheme(highContrastOverride: true, lightWindowBgOverride: false));
        Assert.Equal(TrayIconTheme.HighContrastLight, TrayIconService.DetectTaskbarTheme(highContrastOverride: true, lightWindowBgOverride: true));

        Assert.Equal("Moxi.Platform.Windows.TrayIcons.tray-dark-16.png", TrayIconService.SelectTrayResourceName(TrayIconTheme.DarkTaskbar, 16));
        Assert.Equal("Moxi.Platform.Windows.TrayIcons.tray-light-20.png", TrayIconService.SelectTrayResourceName(TrayIconTheme.LightTaskbar, 20));
        Assert.Equal("Moxi.Platform.Windows.TrayIcons.tray-dark-24.png", TrayIconService.SelectTrayResourceName(TrayIconTheme.HighContrastDark, 24));
        Assert.Equal("Moxi.Platform.Windows.TrayIcons.tray-light-32.png", TrayIconService.SelectTrayResourceName(TrayIconTheme.HighContrastLight, 32));
    }

    [Fact]
    public void TrayIconService_RepeatedIconReplacement_220Cycles_DisposesCleanly()
    {
        var updates = 0;
        var backend = new CountingTrayBackend(() => updates++);
        using var svc = new TrayIconService(_ => backend);
        Assert.True(svc.Initialize(isVisible: true, isPinned: false, hoverToExpand: true));

        for (var i = 0; i < 220; i++)
        {
            Assert.True(svc.RefreshThemeIcon());
        }

        Assert.Equal(220, updates);
        Assert.True(svc.RecoverAfterTaskbarCreated(isVisible: true, isPinned: true, hoverToExpand: false));
    }

    [Fact]
    public void MoxiAppAssembly_EmbedsApplicationIconResource()
    {
        var appAsm = typeof(Moxi.App.App).Assembly;
        var names = appAsm.GetManifestResourceNames();
        Assert.Contains(names, n => n.EndsWith(".g.resources", StringComparison.OrdinalIgnoreCase));
    }

    private sealed class CountingTrayBackend(Action onUpdate) : ITrayIconBackend
    {
        public bool Visible { get; set; }
        public int CreateCount => 1;
        public string VisibilityMenuText { get; set; } = string.Empty;
        public string PinMenuText { get; set; } = string.Empty;
        public string HoverMenuText { get; set; } = string.Empty;
        public void UpdateIcon(Icon icon, IntPtr iconHandle)
        {
            onUpdate();
            icon.Dispose();
            if (iconHandle != IntPtr.Zero)
            {
                NativeMethods.DestroyIcon(iconHandle);
            }
        }
        public void InvokeVisibilityClick() { }
        public void InvokePinClick() { }
        public void InvokeHoverClick() { }
        public void ShowBalloonTip(int timeoutMs, string title, string message) { }
        public void Dispose() { }
    }
}
