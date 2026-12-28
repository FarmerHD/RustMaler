using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;

namespace RustMaler
{
    // Malt wie ein Mensch: erst grobe Tupfer mit großem Pinsel, dann immer feinere dort, wo es noch nicht stimmt
    static class PaintedPlanner
    {
        struct Dab { public int X, Y, Color; }

        public static Plan Create(Color[] target, int cols, int rows, int maxColors, Color? background, Style style, bool[] off, bool fast)
        {
            var n = cols * rows;
            var valid = new bool[n];
            var t = new float[n, 3];
            var now = new float[n, 3];
            var painted = new bool[n];
            var source = new Color[n];
            for (var i = 0; i < n; i++)
            {
                var c = target[i];
                var a = c.A / 255f;
                if (background != null)
                {
                    var b = background.Value;
                    c = Color.FromArgb((int)(c.R * a + b.R * (1 - a)), (int)(c.G * a + b.G * (1 - a)), (int)(c.B * a + b.B * (1 - a)));
                    valid[i] = off == null || !off[i];
                    painted[i] = true;
                    now[i, 0] = b.R; now[i, 1] = b.G; now[i, 2] = b.B;
                }
                else valid[i] = a >= 0.5f;
                source[i] = valid[i] ? Color.FromArgb(c.R, c.G, c.B) : Color.Transparent;
                t[i, 0] = c.R; t[i, 1] = c.G; t[i, 2] = c.B;
            }

            // Bei gemalten Stilen lohnt sich die Hintergrundfarbe auch als normale Farbe
            var palette = Planner.BuildPalette(source, maxColors).ToList();
            if (background != null && palette.All(c => c.ToArgb() != Color.FromArgb(background.Value.R, background.Value.G, background.Value.B).ToArgb()))
                palette.Add(Color.FromArgb(background.Value.R, background.Value.G, background.Value.B));

            var strokes = new List<Stroke>();
            var size = Math.Max(4f, Math.Min(cols, rows) / 5f);
            for (var layer = 0; ; layer++)
            {
                var brush = style == Style.Gemalt ? (size >= 5 ? Brush.Weich : Brush.Rund)
                    : size >= 4 ? (layer % 2 == 0 ? Brush.Kreide : Brush.RauRund) : Brush.Rund;
                var last = size <= 1.5f;
                for (var pass = 0; pass < (size < 4 ? 2 : 1); pass++)
                    Layer(strokes, t, now, painted, valid, palette, cols, rows, size, brush, fast ? 1.8 : 1);
                if (last) break;
                size = Math.Max(1.5f, size / 1.8f);
            }

            var look = new Color[n];
            for (var i = 0; i < n; i++)
                look[i] = painted[i] && (off == null || !off[i]) ? Color.FromArgb(Byte(now[i, 0]), Byte(now[i, 1]), Byte(now[i, 2])) : Color.Transparent;
            var cells = new int[cols, rows];
            for (var i = 0; i < n; i++) cells[i % cols, i / cols] = look[i].A == 0 || !valid[i] ? -1 : Nearest(palette, look[i].R, look[i].G, look[i].B);
            return new Plan { Cells = cells, Cols = cols, Rows = rows, Colors = palette.ToArray(), Strokes = strokes, Background = background, Look = look };
        }

        static int Byte(float v) { return v < 0 ? 0 : v > 255 ? 255 : (int)(v + 0.5f); }

        // Geschätzte Deckkraft der Rust-Pinsel, d = Abstand zur Mitte (0) bis zum Rand (1)
        static float Alpha(Brush brush, float d)
        {
            if (d >= 1) return 0;
            if (brush == Brush.Weich) return (1 - d * d) * (1 - d * d);
            if (brush == Brush.Rund) return 1;
            return d < 0.8f ? 0.8f : 0.4f;
        }

        static void Layer(List<Stroke> strokes, float[,] t, float[,] now, bool[] painted, bool[] valid, List<Color> palette, int cols, int rows, float size, Brush brush, double strict)
        {
            var radius = (int)Math.Ceiling(size / 2);
            var mask = new List<Tuple<int, int, float>>();
            for (var y = -radius; y <= radius; y++)
                for (var x = -radius; x <= radius; x++)
                {
                    var a = Alpha(brush, (float)Math.Sqrt(x * x + y * y) / (size / 2));
                    if (a > 0.02f) mask.Add(Tuple.Create(x, y, a));
                }
            var area = mask.Sum(m => m.Item3);
            var need = (250 + 1800 / Math.Sqrt(area)) * strict; // kleine Tupfer müssen sich mehr lohnen

            // In jedem Kästchen den Punkt mit dem größten Fehler betupfen
            var dabs = new List<Dab>();
            var step = Math.Max(1, (int)(size * 0.5f));
            for (var gy = 0; gy < rows; gy += step)
                for (var gx = 0; gx < cols; gx += step)
                {
                    int bx = -1, by = -1;
                    var worst = 200.0;
                    for (var y = gy; y < Math.Min(rows, gy + step); y++)
                        for (var x = gx; x < Math.Min(cols, gx + step); x++)
                        {
                            var i = y * cols + x;
                            if (!valid[i]) continue;
                            var e = Error(t, now, painted, i);
                            if (e > worst) { worst = e; bx = x; by = y; }
                        }
                    if (bx < 0) continue;
                    var color = Pick(t, valid, palette, cols, rows, bx, by, Math.Max(0, (int)(size / 4)));
                    if (Gain(t, now, painted, valid, palette[color], cols, rows, bx, by, mask) / area > need) dabs.Add(new Dab { X = bx, Y = by, Color = color });
                }

            // Nach Farbe sortiert malen, damit selten gewechselt wird, und nur was dann noch hilft
            foreach (var d in dabs.OrderBy(d => palette[d.Color].GetBrightness()).ThenBy(d => d.Color))
            {
                var c = palette[d.Color];
                if (Gain(t, now, painted, valid, c, cols, rows, d.X, d.Y, mask) / area < need * 0.6) continue;
                foreach (var m in mask)
                {
                    int x = d.X + m.Item1, y = d.Y + m.Item2;
                    if (x < 0 || y < 0 || x >= cols || y >= rows) continue;
                    var i = y * cols + x;
                    var a = painted[i] ? m.Item3 : 1;
                    if (!painted[i] && m.Item3 < 0.3f) continue;
                    now[i, 0] += (c.R - now[i, 0]) * a;
                    now[i, 1] += (c.G - now[i, 1]) * a;
                    now[i, 2] += (c.B - now[i, 2]) * a;
                    painted[i] = true;
                }
                strokes.Add(new Stroke { X1 = d.X, Y1 = d.Y, X2 = d.X, Y2 = d.Y, Color = d.Color, Brush = brush, Size = size });
            }
        }

        const double Empty = 60000; // unbemaltes Holz zählt als großer Fehler

        static double Error(float[,] t, float[,] now, bool[] painted, int i)
        {
            return painted[i] ? Planner.Dist(t[i, 0], t[i, 1], t[i, 2], now[i, 0], now[i, 1], now[i, 2]) : Empty;
        }

        static int Pick(float[,] t, bool[] valid, List<Color> palette, int cols, int rows, int cx, int cy, int r)
        {
            double sr = 0, sg = 0, sb = 0, n = 0;
            for (var y = Math.Max(0, cy - r); y <= Math.Min(rows - 1, cy + r); y++)
                for (var x = Math.Max(0, cx - r); x <= Math.Min(cols - 1, cx + r); x++)
                {
                    var i = y * cols + x;
                    if (!valid[i]) continue;
                    sr += t[i, 0]; sg += t[i, 1]; sb += t[i, 2]; n++;
                }
            return Nearest(palette, sr / n, sg / n, sb / n);
        }

        static int Nearest(List<Color> palette, double r, double g, double b)
        {
            var best = 0;
            var bestD = double.MaxValue;
            for (var i = 0; i < palette.Count; i++)
            {
                var d = Planner.Dist(r, g, b, palette[i].R, palette[i].G, palette[i].B);
                if (d < bestD) { bestD = d; best = i; }
            }
            return best;
        }

        // Wie viel besser wird das Bild durch diesen Tupfer? Übermalen freier Stellen kostet.
        static double Gain(float[,] t, float[,] now, bool[] painted, bool[] valid, Color c, int cols, int rows, int cx, int cy, List<Tuple<int, int, float>> mask)
        {
            double gain = 0;
            foreach (var m in mask)
            {
                int x = cx + m.Item1, y = cy + m.Item2;
                if (x < 0 || y < 0 || x >= cols || y >= rows) continue;
                var i = y * cols + x;
                if (!valid[i]) { if (!painted[i]) gain -= Empty * m.Item3; continue; }
                var a = painted[i] ? m.Item3 : 1;
                if (!painted[i] && m.Item3 < 0.3f) continue;
                float r = now[i, 0] + (c.R - now[i, 0]) * a, g = now[i, 1] + (c.G - now[i, 1]) * a, b = now[i, 2] + (c.B - now[i, 2]) * a;
                gain += Error(t, now, painted, i) - Planner.Dist(t[i, 0], t[i, 1], t[i, 2], r, g, b);
            }
            return gain;
        }
    }
}
