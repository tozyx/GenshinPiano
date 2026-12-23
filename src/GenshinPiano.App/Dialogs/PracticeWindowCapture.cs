using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GenshinPiano.App.Dialogs;

internal static class PracticeWindowCapture
{
    // Copy only the foreground client's pixels, without layered windows or disk storage.
    internal static byte[]? Read(nint window, int width, int height, Int32Rect? region = null)
    {
        if (width <= 0 || height <= 0 || (long)width * height > 10000000) return null;
        var source = GetDC(window);
        if (source == 0) return null;
        var dc = CreateCompatibleDC(source);
        var bitmap = CreateCompatibleBitmap(source, width, height);
        try
        {
            if (dc == 0 || bitmap == 0) return null;
            var old = SelectObject(dc, bitmap);
            if (old == 0) return null;
            var copied = region is { } crop
                ? StretchBlt(dc, 0, 0, width, height, source, crop.X, crop.Y, crop.Width, crop.Height, 0x00CC0020)
                : BitBlt(dc, 0, 0, width, height, source, 0, 0, 0x00CC0020);
            SelectObject(dc, old);
            if (!copied) return null;
            var image = Imaging.CreateBitmapSourceFromHBitmap(bitmap, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            var gray = new FormatConvertedBitmap(image, PixelFormats.Gray8, null, 0);
            var pixels = new byte[width * height];
            gray.CopyPixels(pixels, width, 0);
            return pixels;
        }
        catch (Exception e) when (e is COMException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
        finally
        {
            if (bitmap != 0) DeleteObject(bitmap);
            if (dc != 0) DeleteDC(dc);
            ReleaseDC(window, source);
        }
    }

    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleBitmap(nint dc, int width, int height);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool StretchBlt(nint dst, int x, int y, int w, int h, nint src,
        int sx, int sy, int sourceWidth, int sourceHeight, int op);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(nint dst, int x, int y, int w, int h, nint src, int sx, int sy, int op);
}
