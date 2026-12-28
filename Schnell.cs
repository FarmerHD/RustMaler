using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;

namespace RustMaler
{
    // Sucht die Striche, mit denen das Bild am schnellsten fertig ist: Flächen mit breitem Pinsel,
    // Linien waagerecht und senkrecht gemischt, einzelne kaum sichtbare Krümel weglassen.
    static class FastPlanner
    {
        // Ungefähre Dauer in Millisekunden, nur zum Abwägen
        const int LineCost = 95, DotCost = 38, SizeCost = 550;
        static readonly int[] Widths = { 31, 21, 15, 9, 5, 3 };

        struct Bar { public int X, Y, W, H; }

        // Kleine Farbkrümel an die Umgebung angleichen, wenn der Unterschied gering ist
        public static void Despeckle(int[,] cells, Color[] palette)
        {
            int cols = cells.GetLength(0), rows = cells.GetLength(1);
            var seen = new bool[cols, rows];
            var part = new List<Point>();
            for (var y = 0; y < rows; y++)
                for (var x = 0; x < cols; x++)
                {
                    if (seen[x, y] || cells[x, y] < 0) continue;
                    var color = cells[x, y];
                    var around = new Dictionary<int, int>();
                    part.Clear();
                    part.Add(new Point(x, y));
                    seen[x, y] = true;
                    for (var i = 0; i < part.Count; i++)
                        for (var d = 0; d < 4; d++)
                        {
                            int nx = part[i].X + (d == 0 ? 1 : d == 1 ? -1 : 0), ny = part[i].Y + (d == 2 ? 1 : d == 3 ? -1 : 0);
                            if (nx < 0 || ny < 0 || nx >= cols || ny >= rows || cells[nx, ny] < 0) continue;
                            if (cells[nx, ny] == color) { if (!seen[nx, ny]) { seen[nx, ny] = true; part.Add(new Point(nx, ny)); } }
                            else { int n; around.TryGetValue(cells[nx, ny], out n); around[cells[nx, ny]] = n + 1; }
                        }
                    if (part.Count > 3 || around.Count == 0) continue;
                    var c = palette[color];
                    var best = around.OrderBy(a => Planner.Dist(c.R, c.G, c.B, palette[a.Key].R, palette[a.Key].G, palette[a.Key].B) / a.Value).First().Key;
                    var limit = part.Count == 1 ? 50 : 35; // mittlerer Unterschied je Farbkanal
                    if (Planner.Dist(c.R, c.G, c.B, palette[best].R, palette[best].G, palette[best].B) > 9.0 * limit * limit) continue;
                    foreach (var p in part) cells[p.X, p.Y] = best;
                }
        }

        // Farben sind nach Malreihenfolge nummeriert: über später gemalte Zellen darf ein Strich laufen
        public static List<Stroke> Create(int[,] cells, int colorCount, int firstColor)
        {
            int cols = cells.GetLength(0), rows = cells.GetLength(1);
            var result = new List<Stroke>();
            for (var c = firstColor; c < colorCount; c++)
            {
                var need = new bool[cols, rows];
                var any = false;
                for (var y = 0; y < rows; y++)
                    for (var x = 0; x < cols; x++) if (cells[x, y] == c) need[x, y] = any = true;
                if (!any) continue;

                var thin = Cover(cells, need, c, 1, 1, (bool[,])need.Clone());
                var cost = Cost(thin);
                var chosen = new List<Stroke>();
                var changes = 1;
                foreach (var w in Widths)
                {
                    if (w > Math.Min(cols, rows)) continue;
                    // Ein breiter Strich lohnt sich nur, wenn er mehrere dünne ersetzt
                    var rest = (bool[,])need.Clone();
                    var wide = Cover(cells, need, c, w, w * 3, rest);
                    if (wide.Count == 0) continue;
                    var after = Cover(cells, rest, c, 1, 1, (bool[,])rest.Clone());
                    var total = Cost(chosen) + Cost(wide) + Cost(after) + (changes + 1) * SizeCost;
                    if (total >= cost + (changes == 1 ? 0 : changes * SizeCost)) continue;
                    chosen.AddRange(wide);
                    changes++;
                    cost = Cost(chosen) + Cost(after);
                    thin = after;
                    need = rest;
                }
                foreach (var s in chosen.Concat(thin)) { var t = s; t.Color = c; result.Add(t); }
            }
            return result;
        }

        static int Cost(List<Stroke> strokes) { return strokes.Sum(s => s.X1 == s.X2 && s.Y1 == s.Y2 ? DotCost : LineCost); }

        // Nimmt immer den Strich der Breite w, der die meisten offenen Zellen abdeckt. rest: was danach noch offen ist.
        static List<Stroke> Cover(int[,] cells, bool[,] need, int color, int w, int minGain, bool[,] rest)
        {
            int cols = cells.GetLength(0), rows = cells.GetLength(1);
            var bars = new List<Bar>();
            Collect(cells, color, cols, rows, w, false, bars);
            Collect(cells, color, rows, cols, w, true, bars);

            var buckets = new SortedDictionary<int, Stack<Bar>>(Comparer<int>.Create((a, b) => b.CompareTo(a)));
            Action<Bar, int> put = (b, gain) =>
            {
                if (gain < minGain) return;
                Stack<Bar> stack;
                if (!buckets.TryGetValue(gain, out stack)) buckets[gain] = stack = new Stack<Bar>();
                stack.Push(b);
            };
            foreach (var b in bars) put(b, Gain(rest, b));

            var result = new List<Stroke>();
            while (buckets.Count > 0)
            {
                var top = buckets.First();
                if (top.Value.Count == 0) { buckets.Remove(top.Key); continue; }
                var bar = top.Value.Pop();
                var gain = Gain(rest, bar);
                if (gain < top.Key) { put(bar, gain); continue; } // inzwischen teilweise abgedeckt, neu einsortieren
                if (w == 1) bar = Trim(rest, bar);
                for (var y = bar.Y; y < bar.Y + bar.H; y++)
                    for (var x = bar.X; x < bar.X + bar.W; x++) rest[x, y] = false;
                var h = w / 2;
                result.Add(new Stroke { X1 = bar.X + h, Y1 = bar.Y + h, X2 = bar.X + bar.W - 1 - h, Y2 = bar.Y + bar.H - 1 - h, Brush = Brush.Eckig, Size = w });
            }
            return result;
        }

        static int Gain(bool[,] rest, Bar b)
        {
            var n = 0;
            for (var y = b.Y; y < b.Y + b.H; y++)
                for (var x = b.X; x < b.X + b.W; x++) if (rest[x, y]) n++;
            return n;
        }

        // Alle längstmöglichen Balken der Breite w, die nur über erlaubte Zellen laufen
        static void Collect(int[,] cells, int color, int length, int lines, int w, bool vertical, List<Bar> bars)
        {
            var free = new int[length]; // wie viele erlaubte Zellen in Folge bis zu dieser Zeile
            for (var l = 0; l < lines; l++)
            {
                for (var i = 0; i < length; i++) free[i] = (vertical ? cells[l, i] : cells[i, l]) >= color ? free[i] + 1 : 0;
                for (var i = 0; i < length; i++)
                {
                    if (free[i] < w) continue;
                    var start = i;
                    while (i + 1 < length && free[i + 1] >= w) i++;
                    var n = i - start + 1;
                    if (n < w) continue;
                    bars.Add(vertical ? new Bar { X = l - w + 1, Y = start, W = w, H = n } : new Bar { X = start, Y = l - w + 1, W = n, H = w });
                }
            }
        }

        // Enden ohne offene Zellen abschneiden
        static Bar Trim(bool[,] rest, Bar b)
        {
            int x1 = b.X, x2 = b.X + b.W - 1, y1 = b.Y, y2 = b.Y + b.H - 1;
            while (x1 < x2 && !rest[x1, y1]) x1++;
            while (x2 > x1 && !rest[x2, y1]) x2--;
            while (y1 < y2 && !rest[x1, y1]) y1++;
            while (y2 > y1 && !rest[x1, y2]) y2--;
            return new Bar { X = x1, Y = y1, W = x2 - x1 + 1, H = y2 - y1 + 1 };
        }
    }
}
