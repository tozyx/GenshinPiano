using System.Windows;
using GenshinPiano.Application.Playback;

namespace GenshinPiano.App.Dialogs;

internal static class InstrumentProbe
{
    // Downsample just the key area. Sample the bright key face or rim on
    // multiple rays, avoiding letters at the center and the gaps between pads.
    internal static bool? Read(nint hwnd, int w, int h, PracticeGrid grid)
    {
        double dx = (grid.Right - grid.Left) * w / 6, dy = (grid.Bottom - grid.Top) * h / 2;
        var pitch = Math.Min(dx, dy);
        var pad = pitch * .49;
        int left = Math.Max(0, (int)(grid.Left * w - pad));
        int top = Math.Max(0, (int)(grid.Top * h - pad));
        var region = new Int32Rect(left, top,
            Math.Min(w, (int)Math.Ceiling(grid.Right * w + pad)) - left,
            Math.Min(h, (int)Math.Ceiling(grid.Bottom * h + pad)) - top);
        var scale = Math.Min(1, 112 / pitch);
        int width = (int)(region.Width * scale), height = (int)(region.Height * scale);
        var pixels = PracticeWindowCapture.Read(hwnd, width, height, region);
        if (pixels == null || !pixels.AsSpan().ContainsAnyExceptInRange((byte)0, (byte)8)) return null;

        int found = 0;
        for (var i = 0; i < 21; i++)
        {
            var x = (grid.Left * w + i % 7 * dx - left) * width / region.Width;
            var y = (grid.Top * h + i / 7 * dy - top) * height / region.Height;
            var votes = 0;
            var brightDisk = 0;
            for (int angle = 0; angle < 16; angle++)
            {
                var (sin, cos) = Math.SinCos(angle * Math.PI / 8);
                int Sample(double distance)
                {
                    int px = Math.Clamp((int)(x + distance * cos * pitch * scale), 0, width - 1);
                    int py = Math.Clamp((int)(y + distance * sin * pitch * scale), 0, height - 1);
                    return pixels[py * width + px];
                }
                var outside = Sample(.475);
                var peak = 0;
                for (var j = 24; j <= 54; j++) peak = Math.Max(peak, Sample(j / 128d));
                if (peak > 110 && peak - outside >= 42) votes++;
                if (Sample(.24) - outside >= 10) brightDisk++;
            }
            if (votes >= 7 || brightDisk >= 12) found++;
        }
        // Ambiguous frames (animation, partial occlusion) cannot confirm exit.
        return found >= 10 ? true : found <= 3 ? false : null;
    }
}
