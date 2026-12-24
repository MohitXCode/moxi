using System.Buffers.Binary;
using System.Collections;
using System.Drawing;
using System.IO;
using System.Resources;
using System.Windows.Media.Imaging;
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
    public void MoxiAppAssembly_EmbedsActualDecodableApplicationIconResource()
    {
        var appAsm = typeof(Moxi.App.App).Assembly;
        var gResourcesName = appAsm.GetManifestResourceNames()
            .Single(n => n.EndsWith(".g.resources", StringComparison.OrdinalIgnoreCase));

        using var resStream = appAsm.GetManifestResourceStream(gResourcesName);
        Assert.NotNull(resStream);

        using var reader = new ResourceReader(resStream!);
        byte[]? icoBytes = null;
        foreach (DictionaryEntry entry in reader)
        {
            if (string.Equals(entry.Key?.ToString(), "assets/brand/icons/moxi.ico", StringComparison.OrdinalIgnoreCase)
                && entry.Value is Stream s)
            {
                using (s)
                {
                    using var copy = new MemoryStream();
                    s.CopyTo(copy);
                    icoBytes = copy.ToArray();
                }
                break;
            }
        }

        Assert.NotNull(icoBytes);
        Assert.NotEmpty(icoBytes!);

        // Verify usable after source stream is disposed
        using var decodeStream = new MemoryStream(icoBytes!);
        var decoder = new IconBitmapDecoder(decodeStream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        Assert.Equal(10, decoder.Frames.Count);
        Assert.All(decoder.Frames, frame => Assert.True(frame.PixelWidth > 0 && frame.PixelHeight > 0));
    }

    [Fact]
    public void TrayIconService_ThemeAndSizeSelection_CoversLightDarkHighContrastAndFallback()
    {
        Assert.Equal(TrayIconTheme.DarkTaskbar, TrayIconService.DetectTaskbarTheme(highContrastOverride: false, systemUsesLightThemeOverride: 0));
        Assert.Equal(TrayIconTheme.LightTaskbar, TrayIconService.DetectTaskbarTheme(highContrastOverride: false, systemUsesLightThemeOverride: 1));
        Assert.Equal(TrayIconTheme.DarkTaskbar, TrayIconService.DetectTaskbarTheme(highContrastOverride: false, systemUsesLightThemeOverride: -1));
        Assert.Equal(TrayIconTheme.HighContrastDark, TrayIconService.DetectTaskbarTheme(highContrastOverride: true, lightWindowBgOverride: false));
        Assert.Equal(TrayIconTheme.HighContrastLight, TrayIconService.DetectTaskbarTheme(highContrastOverride: true, lightWindowBgOverride: true));

        Assert.Equal("Moxi.Platform.Windows.TrayIcons.tray-dark-16.png", TrayIconService.SelectTrayResourceName(TrayIconTheme.DarkTaskbar, 16));
        Assert.Equal("Moxi.Platform.Windows.TrayIcons.tray-light-20.png", TrayIconService.SelectTrayResourceName(TrayIconTheme.LightTaskbar, 20));
        Assert.Equal("Moxi.Platform.Windows.TrayIcons.tray-dark-24.png", TrayIconService.SelectTrayResourceName(TrayIconTheme.HighContrastDark, 24));
        Assert.Equal("Moxi.Platform.Windows.TrayIcons.tray-light-32.png", TrayIconService.SelectTrayResourceName(TrayIconTheme.HighContrastLight, 32));
    }

    [Fact]
    public void TrayIconService_OwnershipLifecycle_HandlesSuccessFailurePreservationAndDisposal()
    {
        var initial = TrayIconService.CreateAdaptiveTrayIcon(TrayIconTheme.DarkTaskbar, 16);
        var backend = new TrackingTrayBackend(initial);
        var created = new List<OwnedTrayIcon>();
        bool failCreate = false;
        bool failUpdate = false;

        var svc = new TrayIconService(
            _ => backend,
            (theme, size) =>
            {
                if (failCreate)
                {
                    throw new InvalidOperationException("Simulated icon creation failure.");
                }
                var owned = TrayIconService.CreateAdaptiveTrayIcon(theme, size);
                created.Add(owned);
                return owned;
            });

        var initialTheme = TrayIconService.DetectTaskbarTheme();
        var initialSize = TrayIconService.SelectTrayIconSize(System.Windows.Forms.SystemInformation.SmallIconSize.Width);
        var altTheme = initialTheme == TrayIconTheme.LightTaskbar ? TrayIconTheme.DarkTaskbar : TrayIconTheme.LightTaskbar;

        Assert.True(svc.Initialize(isVisible: true, isPinned: false, hoverToExpand: true));

        // Unchanged theme+size avoids unnecessary recreation
        Assert.True(svc.RefreshAdaptiveIcon(initialTheme, initialSize, force: false));
        Assert.Empty(created);

        // Changed theme replaces icon and disposes previous
        Assert.True(svc.RefreshAdaptiveIcon(altTheme, 20, force: false));
        Assert.Single(created);
        Assert.True(initial.IsDisposed);
        Assert.Same(created[0], backend.Current);
        Assert.False(created[0].IsDisposed);

        // Failed icon creation preserves previous functional icon
        failCreate = true;
        Assert.False(svc.RefreshAdaptiveIcon(TrayIconTheme.DarkTaskbar, 24, force: false));
        Assert.Same(created[0], backend.Current);
        Assert.False(created[0].IsDisposed);
        failCreate = false;

        // Failed backend update disposes candidate and preserves previous functional icon
        backend.ThrowOnUpdate = () => failUpdate;
        failUpdate = true;
        Assert.False(svc.RefreshAdaptiveIcon(TrayIconTheme.DarkTaskbar, 24, force: false));
        Assert.Equal(2, created.Count);
        Assert.True(created[1].IsDisposed);
        Assert.Same(created[0], backend.Current);
        Assert.False(created[0].IsDisposed);
        failUpdate = false;

        // Subsequent recovery succeeds
        Assert.True(svc.RefreshAdaptiveIcon(TrayIconTheme.DarkTaskbar, 24, force: false));
        Assert.Equal(3, created.Count);
        Assert.True(created[0].IsDisposed);
        Assert.Same(created[2], backend.Current);

        // Explorer recovery after replacement preserves visibility and syncs to current OS theme/size
        Assert.True(svc.RecoverAfterTaskbarCreated(isVisible: true, isPinned: true, hoverToExpand: false));
        Assert.True(backend.Visible);
        Assert.Equal(4, created.Count);
        Assert.True(created[2].IsDisposed);

        // Repeated disposal is idempotent and releases current icon
        svc.Dispose();
        svc.Dispose();
        Assert.True(created[3].IsDisposed);

        // Refresh after disposal is a safe no-op
        Assert.False(svc.RefreshAdaptiveIcon(TrayIconTheme.LightTaskbar, 16, force: true));
        Assert.Equal(4, created.Count);
    }

    [Fact]
    public void TrayIconService_RepeatedReplacement_220Cycles_DisposesAllPreviousIcons()
    {
        var initial = TrayIconService.CreateAdaptiveTrayIcon(TrayIconTheme.DarkTaskbar, 16);
        var backend = new TrackingTrayBackend(initial);
        var created = new List<OwnedTrayIcon>();
        using var svc = new TrayIconService(
            _ => backend,
            (theme, size) =>
            {
                var owned = TrayIconService.CreateAdaptiveTrayIcon(theme, size);
                created.Add(owned);
                return owned;
            });

        Assert.True(svc.Initialize(isVisible: true, isPinned: false, hoverToExpand: true));

        for (var i = 0; i < 220; i++)
        {
            var theme = (i % 2 == 0) ? TrayIconTheme.LightTaskbar : TrayIconTheme.DarkTaskbar;
            var size = (i % 4) switch { 0 => 16, 1 => 20, 2 => 24, _ => 32 };
            Assert.True(svc.RefreshAdaptiveIcon(theme, size, force: true));
        }

        Assert.Equal(220, created.Count);
        Assert.True(initial.IsDisposed);
        for (var i = 0; i < 219; i++)
        {
            Assert.True(created[i].IsDisposed);
        }
        Assert.False(created[219].IsDisposed);
    }

    private sealed class TrackingTrayBackend(OwnedTrayIcon initial) : ITrayIconBackend
    {
        public OwnedTrayIcon Current { get; private set; } = initial;
        public Func<bool>? ThrowOnUpdate { get; set; }
        public bool Visible { get; set; }
        public int CreateCount => 1;
        public string VisibilityMenuText { get; set; } = string.Empty;
        public string PinMenuText { get; set; } = string.Empty;
        public string HoverMenuText { get; set; } = string.Empty;

        public void UpdateIcon(OwnedTrayIcon ownedIcon)
        {
            if (ThrowOnUpdate?.Invoke() == true)
            {
                throw new InvalidOperationException("Simulated backend NotifyIcon.Icon failure.");
            }

            var prev = Current;
            Current = ownedIcon;
            prev.Dispose();
        }

        public void InvokeVisibilityClick() { }
        public void InvokePinClick() { }
        public void InvokeHoverClick() { }
        public void ShowBalloonTip(int timeoutMs, string title, string message) { }
        public void Dispose() => Current.Dispose();
    }
}
