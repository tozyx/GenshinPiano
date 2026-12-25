namespace GenshinPiano.Application.Playback;

/// <summary>Find repeated circular rims in a grayscale client-area snapshot.</summary>
public static class PracticeGridDetector
{
    private readonly record struct Circle(double X, double Y, double Diameter);

    public static PracticeGrid? Detect(byte[] pixels, int width, int height)
    {
        if (width < 210 || height < 120 || pixels.LongLength != (long)width * height) return null;
        // Prefer the bright key faces in the lower portion of the game client.
        // The outline pass also handles dark pads and lower contrast layouts.
        return DetectPass(pixels, width, height, true) ?? DetectPass(pixels, width, height, false);
    }

    private static PracticeGrid? DetectPass(byte[] pixels, int width, int height, bool faces)
    {
        var edges = new bool[pixels.Length];
        var start = width * (height / (faces ? 3 : 6));
        for (int i = start; i < pixels.Length - width; i++)
        {
            if (i % width is 0 || i % width == width - 1) continue;
            edges[i] = faces ? pixels[i] >= 213 : Math.Abs(pixels[i + 1] - pixels[i - 1]) +
                       Math.Abs(pixels[i + width] - pixels[i - width]) >= 46;
        }

        int[] neighbors = [-1, 1, -width, width, -width-1, -width+1, width-1, width+1];
        var points = new List<int>();
        var circles = new List<Circle>();
        for (int seed = start; seed < edges.Length; seed++)
        {
            if (!edges[seed]) continue;
            points.Clear();
            points.Add(seed);
            edges[seed] = false;
            int left = width, top = height, right = 0, bottom = 0;
            for (int j = 0; j < points.Count; j++)
            {
                var i = points[j];
                int x = i % width, y = i / width;
                left = Math.Min(left, x); right = Math.Max(right, x);
                top = Math.Min(top, y); bottom = Math.Max(bottom, y);
                foreach (var delta in neighbors)
                {
                    if (!edges[i + delta]) continue;
                    edges[i + delta] = false;
                    points.Add(i + delta);
                }
            }

            double d = right - left;
            if (d < Math.Max(12, width * .02) || d > width / 7.0 || points.Count < d * 2) continue;
            var cx = (left + right) * .5;
            var faceArea = points.Count;
            // The white shortcut label can join the disk. Only trim a narrow,
            // centered extension so the label doesn't pull the fitted center down.
            if (faces && bottom - top > d * 1.1 && bottom - top <= d * 1.35)
            {
                var diskBottom = top + (right - left);
                foreach (var i in points)
                {
                    if (i / width <= diskBottom) continue;
                    if (Math.Abs(i % width - cx) > d * .25)
                    {
                        faceArea = 0;
                        break;
                    }
                    faceArea--;
                }
                if (faceArea == 0) continue;
                bottom = diskBottom;
            }
            if (Math.Abs(bottom - top - d) > d * .1) continue;
            var cy = (top + bottom) * .5;
            if (faces)
            {
                var fill = faceArea / (d * d);
                if (fill is >= .36 and <= .88)
                    circles.Add(new Circle(cx + .5, cy + .5, d));
                if (circles.Count > 100) return null;
                continue;
            }
            var rim = 0;
            uint sectors = 0;
            foreach (var i in points)
            {
                double x = i % width - cx, y = i / width - cy;
                if (Math.Abs(Math.Sqrt(x*x + y*y) - d/2) > Math.Max(3, d*.09)) continue;
                rim++;
                sectors |= 1u << (int)((Math.Atan2(y, x) + Math.PI) * 16 / Math.PI);
            }
            if (rim >= points.Count * .75 && System.Numerics.BitOperations.PopCount(sectors) >= 29)
                circles.Add(new Circle(cx + .5, cy + .5, d));
            if (circles.Count > 160) return null;
        }

        return Fit(circles, width, height);
    }

    // Enumerate widely separated top/bottom anchor pairs, then score the
    // consensus of the whole lattice. Neither endpoint needs to be Q or M.
    private static PracticeGrid? Fit(List<Circle> circles, int width, int height)
    {
        if (circles.Count < 15) return null;
        PracticeGrid? best = null;
        double bestScore = 14;
        var slots = new Circle[21];
        foreach (var a in circles)
        foreach (var b in circles)
        {
            var d = a.Diameter;
            var dy = (b.Y - a.Y) / 2;
            if (dy < d * .94 || dy > d * 3 || Math.Abs(b.Diameter - d) > d * .18) continue;
            for (int span = 6; span >= 3; span--)
            {
                var dx = Math.Abs(b.X - a.X) / span;
                if (dx < d * .94 || dx > d * 3) continue;
                for (int shift = 0; shift <= 6 - span; shift++)
                {
                    var x0 = Math.Min(a.X, b.X) - shift * dx;
                    if (x0 < 0 || x0 + dx * 6 > width) continue;
                    Array.Clear(slots);
                    foreach (var c in circles)
                    {
                        if (Math.Abs(c.Diameter - d) > d * .18) continue;
                        int col = (int)Math.Round((c.X - x0) / dx);
                        int row = (int)Math.Round((c.Y - a.Y) / dy);
                        if (col is < 0 or > 6 || row is < 0 or > 2) continue;
                        if (Math.Abs(c.X - x0 - col * dx) <= d * .13 &&
                            Math.Abs(c.Y - a.Y - row * dy) <= d * .13)
                            slots[row * 7 + col] = c;
                    }

                    // Least squares refit averages out jagged or partially obscured rims.
                    double n = 0, sx = 0, sy = 0, sc = 0, sr = 0, scc = 0, srr = 0, scx = 0, sry = 0;
                    int columns = 0;
                    for (var i = 0; i < slots.Length; i++)
                    {
                        var c = slots[i];
                        if (c.Diameter == 0) continue;
                        int col = i % 7, row = i / 7;
                        columns |= 1 << col;
                        n++; sx += c.X; sy += c.Y; sc += col; sr += row;
                        scc += col * col; srr += row * row; scx += col * c.X; sry += row * c.Y;
                    }
                    if (n < 15 || n + 1 <= bestScore || columns != 127) continue;
                    var pitchX = (n * scx - sc * sx) / (n * scc - sc * sc);
                    var pitchY = (n * sry - sr * sy) / (n * srr - sr * sr);
                    var left = (sx - pitchX * sc) / n;
                    var top = (sy - pitchY * sr) / n;
                    var grid = new PracticeGrid(left / width, top / height,
                        (left + 6 * pitchX) / width, (top + 2 * pitchY) / height);
                    if (!grid.IsValid) continue;
                    var score = n + .5 - Math.Abs((grid.Left + grid.Right) / 2 - .5);
                    if (score <= bestScore) continue;
                    bestScore = score;
                    best = grid;
                    if (n == 21) return grid;
                }
            }
        }
        return best;
    }
}
