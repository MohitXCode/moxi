using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Moxi.Platform.Windows.Shelf;

/// <summary>
/// Bounded, thread-safe file-type icon cache using <c>SHGFI_USEFILEATTRIBUTES</c>.
/// Never accesses disk contents, network locations, or shell preview handlers.
/// Always releases native <c>HICON</c> handles immediately after freezing the WPF <see cref="BitmapSource"/>.
/// </summary>
public sealed class FileIconProvider
{
    private const int MaxCacheEntries = 64;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, ImageSource?> _cache = new(StringComparer.OrdinalIgnoreCase);

    public ImageSource? GetIcon(string extension, bool isDirectory)
    {
        var key = isDirectory ? "<DIR>" : (string.IsNullOrWhiteSpace(extension) ? "<FILE>" : extension.ToLowerInvariant());

        lock (_gate)
        {
            if (_cache.TryGetValue(key, out var cached))
            {
                return cached;
            }
        }

        var icon = LoadShellTypeIcon(key, isDirectory);

        lock (_gate)
        {
            if (_cache.Count >= MaxCacheEntries)
            {
                _cache.Clear();
            }

            _cache[key] = icon;
        }

        return icon;
    }

    public void Clear()
    {
        lock (_gate)
        {
            _cache.Clear();
        }
    }

    private static BitmapSource? LoadShellTypeIcon(string key, bool isDirectory)
    {
        var fakeName = isDirectory ? "folder" : (key == "<FILE>" ? "file" : $"file{key}");
        var attrs = isDirectory ? NativeMethods.FILE_ATTRIBUTE_DIRECTORY : NativeMethods.FILE_ATTRIBUTE_NORMAL;
        var info = new NativeMethods.SHFILEINFO();

        var result = NativeMethods.SHGetFileInfo(
            fakeName,
            attrs,
            ref info,
            (uint)Marshal.SizeOf<NativeMethods.SHFILEINFO>(),
            NativeMethods.SHGFI_USEFILEATTRIBUTES | NativeMethods.SHGFI_ICON | NativeMethods.SHGFI_SMALLICON);

        if (result == IntPtr.Zero || info.hIcon == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var source = Imaging.CreateBitmapSourceFromHIcon(
                info.hIcon,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or COMException)
        {
            return null;
        }
        finally
        {
            NativeMethods.DestroyIcon(info.hIcon);
        }
    }
}
