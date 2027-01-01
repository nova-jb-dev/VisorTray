using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VisorTray.Native;

namespace VisorTray.Services;

internal static class ShellThumbnailService
{
    private const string ShellAppsFolderPrefix = @"shell:AppsFolder\";

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".tif", ".tiff", ".ico"
    };

    public static ImageSource? LoadAppIcon(string? iconPath, string? target, bool isAppUserModelId)
    {
        if (!string.IsNullOrWhiteSpace(iconPath))
        {
            ImageSource? fromIconPath = LoadThumbnailOrIcon(iconPath);
            if (fromIconPath is not null)
            {
                return fromIconPath;
            }
        }

        if (!string.IsNullOrWhiteSpace(target))
        {
            string parsingPath = isAppUserModelId &&
                                 !target.StartsWith(ShellAppsFolderPrefix, StringComparison.OrdinalIgnoreCase)
                ? $"{ShellAppsFolderPrefix}{target}"
                : target;

            return LoadThumbnailOrIcon(parsingPath);
        }

        return null;
    }

    public static ImageSource? LoadThumbnailOrIcon(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        if (path.StartsWith(ShellAppsFolderPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return TryLoadShellItemImage(path, pixelSize: 48);
        }

        if (File.Exists(path))
        {
            string ext = Path.GetExtension(path);
            if (ImageExtensions.Contains(ext))
            {
                ImageSource? thumb = TryLoadImageThumbnail(path);
                if (thumb is not null)
                {
                    return thumb;
                }
            }

            if (string.Equals(ext, ".lnk", StringComparison.OrdinalIgnoreCase))
            {
                ImageSource? cleanShortcutIcon = TryLoadShellItemImage(path, pixelSize: 48);
                if (cleanShortcutIcon is not null)
                {
                    return cleanShortcutIcon;
                }
            }
        }

        return TryLoadShellIcon(path);
    }

    private static ImageSource? TryLoadShellItemImage(string parsingName, int pixelSize)
    {
        NativeMethods.IShellItemImageFactory? factory = null;
        nint hBitmap = nint.Zero;

        try
        {
            Guid iid = NativeMethods.IidShellItemImageFactory;
            int hr = NativeMethods.SHCreateItemFromParsingName(parsingName, nint.Zero, in iid, out factory);
            if (hr < 0 || factory is null)
            {
                return null;
            }

            var size = new NativeMethods.SIZE(pixelSize, pixelSize);

            // Try icon-only first (crisp icon without shortcut overlay), then fall back to plated MSIX/UWP logo tile
            hr = factory.GetImage(size, NativeMethods.SiigbfBiggerSizeOk | NativeMethods.SiigbfIconOnly, out hBitmap);
            if (hr < 0 || hBitmap == nint.Zero)
            {
                hr = factory.GetImage(size, NativeMethods.SiigbfBiggerSizeOk, out hBitmap);
            }

            if (hr < 0 || hBitmap == nint.Zero)
            {
                hr = factory.GetImage(size, NativeMethods.SiigbfResizeToFit, out hBitmap);
            }

            if (hr < 0 || hBitmap == nint.Zero)
            {
                return null;
            }

            return ConvertHBitmapWithAlpha(hBitmap);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hBitmap != nint.Zero)
            {
                NativeMethods.DeleteObject(hBitmap);
            }

            if (factory is not null && Marshal.IsComObject(factory))
            {
                try { Marshal.ReleaseComObject(factory); } catch { /* ignore */ }
            }
        }
    }

    private static ImageSource? ConvertHBitmapWithAlpha(nint hBitmap)
    {
        try
        {
            if (NativeMethods.GetGdiBitmapObject(hBitmap, Marshal.SizeOf<NativeMethods.GDI_BITMAP>(), out var gdiBmp) == 0 ||
                gdiBmp.bmWidth <= 0 || gdiBmp.bmHeight <= 0)
            {
                return null;
            }

            int width = gdiBmp.bmWidth;
            int height = gdiBmp.bmHeight;
            int stride = width * 4;
            byte[] pixels = new byte[stride * height];

            var bmi = new NativeMethods.BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
                biWidth = width,
                biHeight = -height, // top-down DIB
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0 // BI_RGB
            };

            nint hdc = NativeMethods.GetDC(nint.Zero);
            if (hdc == nint.Zero)
            {
                return null;
            }

            int scanLines;
            try
            {
                scanLines = NativeMethods.GetDIBits(hdc, hBitmap, 0, (uint)height, pixels, ref bmi, 0);
            }
            finally
            {
                NativeMethods.ReleaseDC(nint.Zero, hdc);
            }

            if (scanLines == 0)
            {
                return null;
            }

            bool hasAnyAlpha = false;
            bool hasChannelExceedingAlpha = false;
            for (int i = 0; i < pixels.Length; i += 4)
            {
                byte b = pixels[i];
                byte g = pixels[i + 1];
                byte r = pixels[i + 2];
                byte a = pixels[i + 3];

                if (a != 0)
                {
                    hasAnyAlpha = true;
                    if (b > a || g > a || r > a)
                    {
                        hasChannelExceedingAlpha = true;
                    }
                }
            }

            if (!hasAnyAlpha)
            {
                // Legacy opaque 24/32-bit bitmap with zeroed alpha byte
                BitmapSource opaque = Imaging.CreateBitmapSourceFromHBitmap(
                    hBitmap,
                    nint.Zero,
                    Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());
                opaque.Freeze();
                return opaque;
            }

            PixelFormat format = hasChannelExceedingAlpha ? PixelFormats.Bgra32 : PixelFormats.Pbgra32;
            BitmapSource alphaSource = BitmapSource.Create(
                width,
                height,
                96.0,
                96.0,
                format,
                null,
                pixels,
                stride);
            alphaSource.Freeze();
            return alphaSource;
        }
        catch
        {
            return null;
        }
    }

    private static ImageSource? TryLoadImageThumbnail(string filePath)
    {
        try
        {
            // Read bytes into memory first so no file lock is ever held on staged shelf files
            byte[] bytes = File.ReadAllBytes(filePath);
            if (bytes.Length == 0 || bytes.Length > 25 * 1024 * 1024)
            {
                return null;
            }

            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 64;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private static ImageSource? TryLoadShellIcon(string path)
    {
        try
        {
            nint result = NativeMethods.SHGetFileInfoW(
                path,
                0,
                out var shinfo,
                (uint)Marshal.SizeOf<NativeMethods.SHFILEINFO>(),
                NativeMethods.ShgfiIcon | NativeMethods.ShgfiLargeIcon);

            if (result == nint.Zero || shinfo.hIcon == nint.Zero)
            {
                return null;
            }

            try
            {
                BitmapSource source = Imaging.CreateBitmapSourceFromHIcon(
                    shinfo.hIcon,
                    Int32Rect.Empty,
                    BitmapSizeOptions.FromWidthAndHeight(32, 32));
                source.Freeze();
                return source;
            }
            finally
            {
                NativeMethods.DestroyIcon(shinfo.hIcon);
            }
        }
        catch
        {
            return null;
        }
    }
}
