using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace RustMaler
{
    enum Fit { Ganz, Fuellen, Strecken }

    enum Style { Pixel, Gemalt, Rau }

    // Reihenfolge wie im Rust-Editor von links nach rechts
    enum Brush { SehrWeich, Weich, Rund, Eckig, RauRund, Spritzer, Kreide }

    // Strich oder Tupfer (Anfang = Ende). Positionen und Größe in Rasterzellen.
    struct Stroke { public int X1, Y1, X2, Y2, Color; public Brush Brush; public float Size; }

    // Fertiger Malplan: Raster aus Farbnummern (-1 = frei lassen) und die Striche dazu
    class Plan
    {
        public int Cols, Rows;
        public int[,] Cells;
        public Color[] Colors;
        public List<Stroke> Strokes;
        public Color? Background;   // wird vorab mit riesigem Pinsel gefüllt
        public Color[] Look;        // erwartetes Ergebnis, nur bei den gemalten Stilen

        public TimeSpan Estimate(int delay, int colorDelay, bool fast)
        {
            double ms = 0;
            if (fast)
            {
                // Bei rund 60 Bildern pro Sekunde, das echte Tempo wird erst im Spiel gemessen
                foreach (var s in Strokes) ms += s.X1 == s.X2 && s.Y1 == s.Y2 ? 38 : 95;
                for (var i = 0; i < Strokes.Count; i++)
                {
                    if (i == 0 || Strokes[i].Color != Strokes[i - 1].Color) ms += 420;
                    if (i == 0 || Strokes[i].Size != Strokes[i - 1].Size) ms += 550;
                }
                return TimeSpan.FromMilliseconds(ms + 14000);
            }
            foreach (var s in Strokes) ms += s.X1 == s.X2 && s.Y1 == s.Y2 ? 2 * delay + Math.Max(18, delay * 1.5) + 2 : 2 * delay + 4 * Math.Max(20, delay * 1.5) + 4;
            for (var i = 0; i < Strokes.Count; i++)
            {
                if (i == 0 || Strokes[i].Color != Strokes[i - 1].Color) ms += colorDelay + 480;
                if (i == 0 || Strokes[i].Size != Strokes[i - 1].Size) ms += 500;
            }
            ms += 9000; // Leinwand suchen, Pinsel messen, Hintergrund
            return TimeSpan.FromMilliseconds(ms);
        }

        public Bitmap Render(int scale)
        {
            var bmp = new Bitmap(Cols * scale, Rows * scale, PixelFormat.Format32bppArgb);
            if (Look != null)
            {
                for (var y = 0; y < bmp.Height; y++)
                    for (var x = 0; x < bmp.Width; x++) bmp.SetPixel(x, y, Look[y / scale * Cols + x / scale]);
                return bmp;
            }
            using (var g = Graphics.FromImage(bmp))
            {
                var brushes = Colors.Select(c => new SolidBrush(c)).ToArray();
                for (var y = 0; y < Rows; y++)
                    for (var x = 0; x < Cols; x++)
                        if (Cells[x, y] >= 0) g.FillRectangle(brushes[Cells[x, y]], x * scale, y * scale, scale, scale);
                foreach (var b in brushes) b.Dispose();
            }
            return bmp;
        }
    }

    static class Planner
    {
        public static Plan FromImage(Bitmap image, int cols, int rows, int maxColors, bool dither, Fit fit, Color? background, Style style, bool[] off, bool fast)
        {
            var pixels = Scale(image, cols, rows, fit);
            if (off != null) // Kerben und Lücken im Schild
                for (var i = 0; i < pixels.Length; i++) if (off[i]) pixels[i] = Color.Transparent;
            if (style != Style.Pixel) return PaintedPlanner.Create(pixels, cols, rows, maxColors, background, style, off, fast);
            if (background == null)
            {
                var colors = BuildPalette(pixels, maxColors);
                var plain = Assign(pixels, cols, rows, colors, dither);
                if (fast) FastPlanner.Despeckle(plain, colors);
                var result = Build(plain, colors, -1);
                if (fast) result.Strokes = FastPlanner.Create(result.Cells, result.Colors.Length, 0);
                return result;
            }

            // Freie Stellen bekommen genau die Hintergrundfarbe, halb durchsichtige werden damit gemischt
            var bg = background.Value;
            var free = pixels.Select(p => p.A < 8).ToArray();
            var visible = new Color[pixels.Length];
            for (var i = 0; i < pixels.Length; i++)
            {
                var p = pixels[i];
                var a = p.A / 255.0;
                visible[i] = free[i] ? Color.Transparent
                    : Color.FromArgb(Clamp(p.R * a + bg.R * (1 - a)), Clamp(p.G * a + bg.G * (1 - a)), Clamp(p.B * a + bg.B * (1 - a)));
            }
            var palette = BuildPalette(visible, Math.Max(1, maxColors - 1)).Where(c => c.ToArgb() != bg.ToArgb())
                .Concat(new[] { Color.FromArgb(bg.R, bg.G, bg.B) }).ToArray();
            var cells = Assign(visible, cols, rows, palette, dither);
            for (var y = 0; y < rows; y++)
                for (var x = 0; x < cols; x++)
                    if (free[y * cols + x]) cells[x, y] = off != null && off[y * cols + x] ? -1 : palette.Length - 1;
            if (fast) FastPlanner.Despeckle(cells, palette);
            var plan = Build(cells, palette, palette.Length - 1);
            // Der Hintergrund wird vorab gefüllt, seine Striche entfallen
            var bgIndex = Array.FindIndex(plan.Colors, c => c.ToArgb() == palette[palette.Length - 1].ToArgb());
            if (fast) plan.Strokes = FastPlanner.Create(plan.Cells, plan.Colors.Length, bgIndex + 1);
            else plan.Strokes.RemoveAll(s => s.Color == bgIndex);
            plan.Background = palette[palette.Length - 1];
            return plan;
        }

        // Farbbalken aus je vier Zeilen: zeigt, ob Farbwechsel klappt und der Pinsel breit genug ist
        public static Plan TestPattern(int cols, int rows)
        {
            var colors = new[] { Color.Red, Color.Lime, Color.Blue, Color.Yellow, Color.White };
            var cells = new int[cols, rows];
            for (var y = 0; y < rows; y++)
                for (var x = 0; x < cols; x++)
                    cells[x, y] = y / 4 < colors.Length && x < 24 ? y / 4 : -1;
            return Build(cells, colors, -1);
        }

        static Color[] Scale(Bitmap src, int cols, int rows, Fit fit)
        {
            float w = cols, h = rows;
            if (fit != Fit.Strecken)
            {
                float sx = cols / (float)src.Width, sy = rows / (float)src.Height;
                var s = fit == Fit.Ganz ? Math.Min(sx, sy) : Math.Max(sx, sy);
                w = Math.Max(1, src.Width * s);
                h = Math.Max(1, src.Height * s);
            }
            var target = new Rectangle((int)Math.Round((cols - w) / 2), (int)Math.Round((rows - h) / 2),
                Math.Max(1, (int)Math.Round(w)), Math.Max(1, (int)Math.Round(h)));

            var result = new Color[cols * rows];
            using (var bmp = new Bitmap(cols, rows, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(bmp))
                using (var wrap = new ImageAttributes())
                {
                    wrap.SetWrapMode(WrapMode.TileFlipXY);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(src, target, 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, wrap);
                }
                for (var y = 0; y < rows; y++)
                    for (var x = 0; x < cols; x++)
                        result[y * cols + x] = bmp.GetPixel(x, y);
            }
            return result;
        }

        class Bin { public double R, G, B; public int N; }

        public static double Dist(double r1, double g1, double b1, double r2, double g2, double b2)
        {
            double r = r1 - r2, g = g1 - g2, b = b1 - b2;
            return 2 * r * r + 4 * g * g + 3 * b * b;
        }

        // Median-Cut als Start, danach mit K-Means verfeinert
        public static Color[] BuildPalette(Color[] pixels, int max)
        {
            var map = new Dictionary<int, Bin>();
            foreach (var p in pixels)
            {
                if (p.A < 128) continue;
                var key = (p.R >> 3) << 10 | (p.G >> 3) << 5 | (p.B >> 3);
                Bin bin;
                if (!map.TryGetValue(key, out bin)) map[key] = bin = new Bin();
                bin.R += p.R; bin.G += p.G; bin.B += p.B; bin.N++;
            }
            if (map.Count == 0) return new Color[0];
            var bins = map.Values.ToList();
            foreach (var b in bins) { b.R /= b.N; b.G /= b.N; b.B /= b.N; }

            var boxes = new List<List<Bin>> { bins };
            while (boxes.Count < max)
            {
                List<Bin> best = null;
                var bestScore = 0.0;
                var bestAxis = 0;
                foreach (var box in boxes)
                {
                    if (box.Count < 2) continue;
                    var weight = Math.Sqrt(box.Sum(b => b.N));
                    for (var axis = 0; axis < 3; axis++)
                    {
                        var score = (box.Max(b => Axis(b, axis)) - box.Min(b => Axis(b, axis))) * weight;
                        if (score > bestScore) { bestScore = score; best = box; bestAxis = axis; }
                    }
                }
                if (best == null) break;
                var sorted = best.OrderBy(b => Axis(b, bestAxis)).ToList();
                int half = sorted.Sum(b => b.N) / 2, sum = 0, cut = 0;
                while (cut < sorted.Count - 1 && (cut == 0 || sum < half)) sum += sorted[cut++].N;
                boxes.Remove(best);
                boxes.Add(sorted.GetRange(0, cut));
                boxes.Add(sorted.GetRange(cut, sorted.Count - cut));
            }

            var centers = boxes.Select(Average).ToList();
            for (var round = 0; round < 8; round++)
            {
                var groups = centers.Select(c => new List<Bin>()).ToList();
                foreach (var b in bins) groups[Nearest(centers, b.R, b.G, b.B)].Add(b);
                for (var i = 0; i < centers.Count; i++)
                    if (groups[i].Count > 0) centers[i] = Average(groups[i]);
            }
            return centers.Select(c => Color.FromArgb(Clamp(c.R), Clamp(c.G), Clamp(c.B))).Distinct().ToArray();
        }

        static double Axis(Bin b, int axis) { return axis == 0 ? b.R : axis == 1 ? b.G * 1.4 : b.B; }

        static Bin Average(List<Bin> list)
        {
            double n = list.Sum(b => b.N);
            return new Bin { R = list.Sum(b => b.R * b.N) / n, G = list.Sum(b => b.G * b.N) / n, B = list.Sum(b => b.B * b.N) / n, N = (int)n };
        }

        static int Nearest(List<Bin> centers, double r, double g, double b)
        {
            var best = 0;
            var bestD = double.MaxValue;
            for (var i = 0; i < centers.Count; i++)
            {
                var d = Dist(r, g, b, centers[i].R, centers[i].G, centers[i].B);
                if (d < bestD) { bestD = d; best = i; }
            }
            return best;
        }

        static int Clamp(double v) { return v < 0 ? 0 : v > 255 ? 255 : (int)Math.Round(v); }

        static int[,] Assign(Color[] pixels, int cols, int rows, Color[] palette, bool dither)
        {
            var centers = palette.Select(c => new Bin { R = c.R, G = c.G, B = c.B }).ToList();
            var cells = new int[cols, rows];
            var err = new double[cols + 2, rows + 1, 3];
            for (var y = 0; y < rows; y++)
                for (var x = 0; x < cols; x++)
                {
                    var p = pixels[y * cols + x];
                    if (p.A < 128 || centers.Count == 0) { cells[x, y] = -1; continue; }
                    double r = Clamp(p.R + err[x + 1, y, 0]), g = Clamp(p.G + err[x + 1, y, 1]), b = Clamp(p.B + err[x + 1, y, 2]);
                    var i = Nearest(centers, r, g, b);
                    cells[x, y] = i;
                    if (!dither) continue;
                    var e = new[] { r - centers[i].R, g - centers[i].G, b - centers[i].B };
                    for (var k = 0; k < 3; k++)
                    {
                        err[x + 2, y, k] += e[k] * 7 / 16;
                        err[x, y + 1, k] += e[k] * 3 / 16;
                        err[x + 1, y + 1, k] += e[k] * 5 / 16;
                        err[x + 2, y + 1, k] += e[k] / 16;
                    }
                }
            return cells;
        }

        // Hintergrund (first) und dann die häufigste Farbe zuerst. Ein Strich darf über Zellen laufen, die erst später gemalt werden,
        // dadurch entstehen lange Striche statt vieler kleiner.
        static Plan Build(int[,] cells, Color[] palette, int first)
        {
            int cols = cells.GetLength(0), rows = cells.GetLength(1);
            var count = new int[palette.Length];
            foreach (var c in cells) if (c >= 0) count[c]++;
            var order = Enumerable.Range(0, palette.Length).Where(i => count[i] > 0).OrderByDescending(i => i == first ? int.MaxValue : count[i]).ToList();
            var rank = new int[palette.Length];
            for (var i = 0; i < order.Count; i++) rank[order[i]] = i;
            for (var y = 0; y < rows; y++)
                for (var x = 0; x < cols; x++)
                    if (cells[x, y] >= 0) cells[x, y] = rank[cells[x, y]];

            var strokes = new List<Stroke>();
            for (var c = 0; c < order.Count; c++)
            {
                var h = Lines(cells, c, cols, rows, false);
                var v = Lines(cells, c, rows, cols, true);
                strokes.AddRange(h.Count <= v.Count ? h : v);
            }
            return new Plan { Cols = cols, Rows = rows, Cells = cells, Colors = order.Select(i => palette[i]).ToArray(), Strokes = strokes };
        }

        // Striche nur für die angegebenen Zellen (Farbnummer, -1 = in Ordnung)
        public static List<Stroke> Repair(int[,] cells, Plan plan)
        {
            int cols = plan.Cols, rows = plan.Rows;
            var result = new List<Stroke>();
            for (var c = 0; c < plan.Colors.Length; c++)
            {
                if (plan.Look != null)
                {
                    for (var y = 0; y < rows; y++)
                        for (var x = 0; x < cols; x++)
                            if (cells[x, y] == c) result.Add(new Stroke { X1 = x, Y1 = y, X2 = x, Y2 = y, Color = c, Brush = Brush.Rund, Size = 1.5f });
                    continue;
                }
                // Nur zusammenhängende Stellen verbinden, damit nichts Richtiges übermalt wird
                var own = new int[cols, rows];
                for (var y = 0; y < rows; y++)
                    for (var x = 0; x < cols; x++) own[x, y] = cells[x, y] == c ? c : -1;
                var h = Lines(own, c, cols, rows, false);
                var v = Lines(own, c, rows, cols, true);
                result.AddRange(h.Count <= v.Count ? h : v);
            }
            return result;
        }

        static List<Stroke> Lines(int[,] cells, int color, int length, int lines, bool vertical)
        {
            var result = new List<Stroke>();
            for (var l = 0; l < lines; l++)
                for (var i = 0; i < length; i++)
                {
                    if ((vertical ? cells[l, i] : cells[i, l]) != color) continue;
                    var end = i;
                    for (var k = i + 1; k < length; k++)
                    {
                        var v = vertical ? cells[l, k] : cells[k, l];
                        if (v < color) break;
                        if (v == color) end = k;
                    }
                    result.Add(vertical
                        ? new Stroke { X1 = l, Y1 = i, X2 = l, Y2 = end, Color = color, Brush = Brush.Eckig, Size = 1 }
                        : new Stroke { X1 = i, Y1 = l, X2 = end, Y2 = l, Color = color, Brush = Brush.Eckig, Size = 1 });
                    i = end;
                }
            return result;
        }
    }
}
