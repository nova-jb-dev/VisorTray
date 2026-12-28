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
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".tif", ".tiff", ".ico"
    };

    public static ImageSource? LoadThumbnailOrIcon(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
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
        }

        return TryLoadShellIcon(path);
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
