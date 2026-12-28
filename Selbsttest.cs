using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace RustMaler
{
    // Was der nachgebaute Editor beim Ziehen malt
    enum SimLines { NurMitUmschalt, NurInSchritten, Nie }

    // Nachgebauter Schild-Editor. Verhält sich wie auf dem Screenshot aus Rust: Ohne Umschalt malt ein
    // schneller Zug nur den Anfangspunkt. Startet mit aktivem Radierer.
    class SimInput : IInput
    {
        public readonly Bitmap Screen;
        public double smallest = 100;
        public int Misclicks, ChatOpened, Lost;
        readonly Random luck = new Random(5);
        bool unreliable; // nach dem Hintergrund gehen 2 % der Striche verloren
        public double Ms;
        public readonly Color Wood = Color.FromArgb(180, 150, 120);
        readonly Rectangle client, canvas;
        readonly int frame;
        readonly Rectangle[] notches;
        readonly SimLines lines;
        readonly EditorLayout layout;
        readonly double pixelsPerSize;
        readonly List<Bitmap> history = new List<Bitmap>();
        Point pos, field;
        bool down, painting, focus, ctrl, shift, selected, eraser = true;
        string text = "";
        double size = 2;
        Brush brush = Brush.Weich;
        Color color = Color.Black;

        public SimInput(Rectangle client, Rectangle canvas, int frame, bool ragged, double pixelsPerSize, SimLines lines)
        {
            this.client = client; this.canvas = canvas; this.pixelsPerSize = pixelsPerSize; this.lines = lines; this.frame = frame;
            layout = new EditorLayout(client);
            Screen = new Bitmap(client.Width, client.Height, PixelFormat.Format32bppRgb);
            var back = Color.FromArgb(50, 45, 44);
            using (var g = Graphics.FromImage(Screen))
            {
                g.Clear(back);
                g.FillRectangle(Brushes.White, 100, client.Height - 230, 300, 40); // Chat
            }
            Fill(Rectangle.Inflate(canvas, frame + 1, frame + 1), Color.Black);
            Fill(Rectangle.Inflate(canvas, frame, frame), Color.FromArgb(100, 75, 50));
            Fill(canvas, Wood);
            notches = !ragged ? new Rectangle[0] : new[] { new Rectangle(canvas.Left - 1, canvas.Top + 60, 12, 9), new Rectangle(canvas.Right - 14, canvas.Top + 25, 15, 6) };
            foreach (var n in notches) Fill(n, back);
            // Ritzen zwischen den Brettern nehmen keine Farbe an
            cracks = !ragged ? new Rectangle[0] : new[] { 42, 84, 126, 168, 210 }.Select(y => new Rectangle(canvas.Left, canvas.Top + y, canvas.Width, 1)).ToArray();
            foreach (var n in cracks) Fill(n, Color.FromArgb(120, 85, 45));
        }

        readonly Rectangle[] cracks;
        public bool OnCrack(Point p) { return cracks.Any(n => n.Contains(p)); }

        public bool OnCanvas(Point p) { return canvas.Contains(p) && !notches.Any(n => n.Contains(p)); }

        void Fill(Rectangle r, Color c)
        {
            using (var g = Graphics.FromImage(Screen))
            using (var b = new SolidBrush(c)) g.FillRectangle(b, r);
        }

        static bool Hit(Point a, Point b) { return Math.Abs(a.X - b.X) < 14 && Math.Abs(a.Y - b.Y) < 14; }
        static Rectangle Around(Point p, int r) { return new Rectangle(p.X - r, p.Y - r, 2 * r, 2 * r); }

        public void Begin() { }
        public Rectangle Client() { return client; }
        public string Disturbed() { return null; }
        // Wie im Spiel: Maus und Umschalt werden nur einmal pro Bild abgefragt
        public double FrameMs = 14.4, Jitter; // Jitter: nach dem Hintergrund brauchen Bilder bis zu so viel länger
        public double Now { get { return Ms; } }
        double nextFrame;
        Point rawPos;
        bool rawDown, rawShift;

        public void Wait(int ms)
        {
            Ms += ms;
            while (nextFrame <= Ms)
            {
                nextFrame += FrameMs * (1 + (unreliable ? Jitter * luck.NextDouble() : 0));
                var fresh = pos != rawPos;
                // Fallen Maus- und Umschalttaste ins selbe Bild, ist die Reihenfolge Glückssache
                var race = shift && !rawShift && down && !rawDown && luck.NextDouble() < 0.5;
                if (rawShift && !shift && fresh && down && luck.NextDouble() < 0.45) noLine = true; // Umschalt kam zu spät
                if (!race) shift = rawShift;
                if (fresh) Moved(rawPos.X, rawPos.Y);
                if (rawDown != down) Pressed(rawDown, fresh);
            }
        }

        public void Move(int x, int y) { rawPos = new Point(x, y); }
        public void Button(bool d) { rawDown = d; }
        public Bitmap Grab(Rectangle area) { return Screen.Clone(area, PixelFormat.Format32bppRgb); }

        void Moved(int x, int y)
        {
            var from = pos;
            pos = new Point(x, y);
            if (!painting || !OnCanvas(from) || !OnCanvas(pos)) return;
            var distance = Math.Max(Math.Abs(from.X - x), Math.Abs(from.Y - y));
            if (lines == SimLines.NurInSchritten && distance <= 10) Stamp(from, pos);
        }

        Point start;
        bool noLine;
        bool anchored; // Klick kam auf einer schon bekannten Mausposition an

        void Pressed(bool d, bool fresh)
        {
            anchored = !fresh;
            if (d && !down)
            {
                if (focus && !Hit(pos, field)) Commit();
                focus = false;
                foreach (var f in new[] { layout.HexField, layout.SizeField, layout.SpacingField, layout.OpacityField })
                    if (Hit(pos, f)) { focus = true; field = f; }
                painting = OnCanvas(pos);
                var lost = painting && unreliable && luck.NextDouble() < 0.02;
                var shape = Array.FindIndex((Brush[])Enum.GetValues(typeof(Brush)), b => Hit(pos, layout.BrushShape(b)));
                if (lost) { painting = false; Lost++; }
                else if (painting)
                {
                    history.Add(Screen.Clone(canvas, PixelFormat.Format32bppRgb));
                    if (history.Count > 5) { history[0].Dispose(); history.RemoveAt(0); }
                    if (anchored) Stamp(pos, pos);
                }
                else if (shape >= 0) brush = (Brush)shape;
                else if (Hit(pos, layout.BrushTool)) { eraser = false; Fill(Around(layout.BrushTool, 20 * client.Height / 1080), Color.FromArgb(115, 164, 68)); }
                else if (Hit(pos, layout.Undo) && history.Count > 0)
                {
                    using (var g = Graphics.FromImage(Screen)) g.DrawImageUnscaled(history[history.Count - 1], canvas.Location);
                    history.RemoveAt(history.Count - 1);
                }
                else if (!focus && !Hit(pos, layout.Neutral) && !Hit(pos, layout.Undo) && !Rectangle.Inflate(canvas, frame + 5, frame + 5).Contains(pos)) Misclicks++;
            }
            if (!d && down && painting && lines == SimLines.NurMitUmschalt && shift && !fresh && !noLine) Stamp(start, pos);
            down = d;
            if (d) { start = pos; noLine = false; } else painting = false;
        }

        public void Key(byte vk, bool d)
        {
            if (vk == 0x11) { ctrl = d; return; }
            if (vk == 0x10) { rawShift = d; return; }
            if (!d) return;
            if (vk == 0x0D) { ChatOpened++; return; }
            if (!focus) { Misclicks++; return; }
            if (ctrl && vk == 'A') { selected = true; return; }
            if (selected) { text = ""; selected = false; }
            text += vk == 0xBE ? '.' : (char)vk;
        }

        void Commit()
        {
            if (field == layout.SizeField) {
                size = double.Parse(text, CultureInfo.InvariantCulture);
                if (size == 100) unreliable = true;
                Fill(Around(layout.SizeField, 18), Color.FromArgb(50, 45, 44));
                using (var g = Graphics.FromImage(Screen))
                using (var font = new Font("Segoe UI", 9)) g.DrawString(text, font, Brushes.White, layout.SizeField.X - 16, layout.SizeField.Y - 8);
            }
            if (field != layout.HexField) return;
            color = Color.FromArgb(255, Color.FromArgb(int.Parse(text, NumberStyles.HexNumber)));
            Fill(Around(layout.Swatch, 20), color);
        }

        // Licht im Editor: auf dem Schild sehen Farben etwas anders aus als im Farbfeld
        public static Color Shade(Color c) { return Color.FromArgb(255, (int)(c.R * 0.86 + 26), (int)(c.G * 0.88 + 22), (int)(c.B * 0.88 + 22)); }

        void Stamp(Point a, Point b)
        {
            var w = Math.Max(1, (int)Math.Round(size * pixelsPerSize)) + 1; // weicher Rand: etwas breiter als eingestellt
            if (size < smallest) smallest = size;
            var r = new Rectangle(Math.Min(a.X, b.X) - w / 2, Math.Min(a.Y, b.Y) - w / 2, Math.Abs(a.X - b.X) + w, Math.Abs(a.Y - b.Y) + w);
            var c = eraser ? Wood : Shade(color);
            using (var g = Graphics.FromImage(Screen))
            {
                g.SetClip(canvas);
                foreach (var n in notches.Concat(cracks)) g.ExcludeClip(n);
                if (brush == Brush.Eckig && a.X != b.X && a.Y != b.Y) using (var s = new Pen(c, w)) g.DrawLine(s, a, b); // schräg
                else if (brush == Brush.Eckig) using (var s = new SolidBrush(c)) g.FillRectangle(s, r);
                else if (brush == Brush.Rund) using (var s = new SolidBrush(c)) g.FillEllipse(s, r);
                else if (brush == Brush.Weich)
                    using (var path = new GraphicsPath())
                    {
                        path.AddEllipse(r);
                        using (var s = new PathGradientBrush(path) { CenterColor = c, SurroundColors = new[] { Color.FromArgb(0, c) } }) g.FillPath(s, path);
                    }
                else
                {
                    // Raue Pinsel: viele zufällige Krümel
                    var random = new Random(a.X * 7919 + a.Y);
                    using (var s = new SolidBrush(c))
                        for (var i = 0; i < 60; i++)
                        {
                            double angle = random.NextDouble() * 6.283, d = Math.Sqrt(random.NextDouble()) * w * 0.45;
                            var k = Math.Max(1f, w * 0.16f);
                            g.FillEllipse(s, (float)(a.X + Math.Cos(angle) * d - k / 2), (float)(a.Y + Math.Sin(angle) * d - k / 2), k, k);
                        }
                }
            }
        }
    }

    static class SelfTest
    {
        class Case
        {
            public string Name;
            public Rectangle Client = new Rectangle(0, 0, 1920, 1080), Canvas;
            public int Cell = 2, Frame; // Cell = SIZE
            public bool Ragged;
            public double PerSize = 2;
            public Color? Bg = Color.FromArgb(128, 128, 128);
            public Style Style;
            public SimLines Lines;
            public double FrameMs = 14.4, Jitter;
            public bool Fast = true;
            public int Delay = 12;
        }

        public static int Run(string imagePath, string outDir, int part)
        {
            var wood = new Rectangle(506, 409, 484, 253);
            var cases = new[]
            {
                new Case { Name = "holzschild_pixel", Canvas = wood, Ragged = true, Cell = 1 },
                new Case { Name = "holzschild_gemalt", Canvas = wood, Ragged = true, Style = Style.Gemalt },
                new Case { Name = "holzschild_rau", Canvas = wood, Ragged = true, Style = Style.Rau },
                new Case { Name = "holzschild_genau", Canvas = wood, Ragged = true, Fast = false, Delay = 5 },
                new Case { Name = "holzschild_40fps", Canvas = wood, Ragged = true, FrameMs = 25 },
                new Case { Name = "fps_schwankt", Canvas = wood, Ragged = true, Jitter = 1 },
                new Case { Name = "fps_schwankt_fein", Canvas = wood, Ragged = true, Cell = 1, Jitter = 1.5 },
                new Case { Name = "holzschild_144fps", Canvas = wood, Ragged = true, Cell = 1, FrameMs = 6.94 },
                new Case { Name = "holzschild_genau_fein", Canvas = wood, Ragged = true, Cell = 1, Fast = false },
                new Case { Name = "rahmen_hoch", Canvas = new Rectangle(585, 300, 311, 489), Frame = 47, PerSize = 1.5, Bg = Color.White },
                new Case { Name = "ohne_hintergrund", Canvas = new Rectangle(303, 357, 883, 363), Cell = 1, PerSize = 3.4, Bg = null },
                new Case { Name = "gemalt_ohne_hintergrund", Canvas = wood, Bg = null, Style = Style.Gemalt },
                new Case { Name = "nur_schritte", Canvas = wood, Lines = SimLines.NurInSchritten },
                new Case { Name = "keine_linien_1440p", Client = new Rectangle(0, 0, 2560, 1440), Canvas = new Rectangle(589, 451, 807, 533), PerSize = 3.2, Lines = SimLines.Nie }
            };
            // Zwei Hälften, damit sie gleichzeitig laufen können
            cases = cases.Where((c, i) => i % 2 == part).ToArray();
            var results = new string[cases.Length];
            var data = File.ReadAllBytes(imagePath);
            Parallel.For(0, cases.Length, new ParallelOptions { MaxDegreeOfParallelism = 2 }, i => results[i] = RunCase(cases[i], data, outDir));
            var failed = results.Count(r => !r.StartsWith("OK"));
            File.WriteAllLines(Path.Combine(outDir, "ergebnis" + part + ".txt"), results.Concat(new[] { failed == 0 ? "ALLES OK" : failed + " FEHLGESCHLAGEN" }));
            return failed;
        }

        static string RunCase(Case c, byte[] data, string outDir)
        {
            using (var img = new Bitmap(new MemoryStream(data)))
            {
                var sim = new SimInput(c.Client, c.Canvas, c.Frame, c.Ragged, c.PerSize, c.Lines) { FrameMs = c.FrameMs, Jitter = c.Jitter };
                var p = new Painter
                {
                    Input = sim, Fast = c.Fast, Delay = c.Delay,
                    MakePlan = (size, off, pixels) =>
                    {
                        var grid = Painter.Grid(size, pixels, c.Cell);
                        int cols = grid.Width, rows = grid.Height;
                        return Planner.FromImage(img, cols, rows, 16, false, Fit.Ganz, c.Bg, c.Style, Painter.Shrink(off, size, cols, rows), c.Fast);
                    }
                };
                p.LogFolder = Path.Combine(outDir, c.Name);
                Directory.CreateDirectory(p.LogFolder);
                var thread = new Thread(p.Run);
                thread.Start();
                // Eine Pause setzt hier niemand fort, also abbrechen und den Grund melden
                var pause = "";
                for (var i = 0; !thread.Join(50); i++)
                    if (p.Paused || i > 1000) { if (pause == "") pause = (p.Paused ? "" : "Zeit abgelaufen: ") + p.Info + " | "; p.Stop = true; }

                double error = 0, blank = 0;
                int wrong = 0, cells = 0;
                if (p.Plan != null)
                    using (var want = p.Plan.Render(1))
                        for (var y = 0; y < p.Plan.Rows; y++)
                            for (var x = 0; x < p.Plan.Cols; x++)
                            {
                                var q = new Point(p.Canvas.Left + (int)((x + 0.5) * p.Canvas.Width / p.Plan.Cols), p.Canvas.Top + (int)((y + 0.5) * p.Canvas.Height / p.Plan.Rows));
                                if (!sim.OnCanvas(q) || sim.OnCrack(q)) continue;
                                var expected = want.GetPixel(x, y).A == 0 ? sim.Wood : SimInput.Shade(want.GetPixel(x, y));
                                var got = sim.Screen.GetPixel(q.X, q.Y);
                                cells++;
                                if (Difference(got, expected) > 25) wrong++; // sichtbar falsch
                                error += Difference(got, expected);
                                blank += Difference(c.Bg == null ? sim.Wood : SimInput.Shade(c.Bg.Value), expected);
                            }
                sim.Screen.Save(Path.Combine(outDir, c.Name + ".png"), ImageFormat.Png);

                // 3 Pixel Toleranz: die Umrisslinie wird großzügig abgezogen
                var found = Math.Abs(p.Canvas.Left - c.Canvas.Left) <= 3 && Math.Abs(p.Canvas.Top - c.Canvas.Top) <= 3
                    && Math.Abs(p.Canvas.Right - c.Canvas.Right) <= 3 && Math.Abs(p.Canvas.Bottom - c.Canvas.Bottom) <= 3;
                // Pixel-Stil muss (fast) exakt stimmen, gemalte Stile nur deutlich näher am Bild sein als die leere Fläche
                var good = cells > 0 && p.FixTime <= 65000 && (c.Style != Style.Pixel || p.LeftOver <= cells / 50) && (c.Style == Style.Pixel ? wrong <= cells / 200 && error / cells < 1.5 : error < blank * 0.5);
                return string.Format("{0} {1}: Leinwand {2} (soll {3}), {4}, {5} Striche, {6:0.00} % sichtbar falsch, Abweichung {7:0.0} (leer {8:0.0}), {9} Fehlklicks, kleinste SIZE {19:0.00}, {15} verloren, nach 1. Durchgang {17:0.00} % offen, Nachbessern {18:0} s, Raster {16}, {10}x Enter, {11:0.0} min (geschätzt {12:0.0}) | {13}{14}",
                    good && found && (c.Style != Style.Pixel || Math.Abs(sim.smallest - c.Cell) < 0.001) && sim.Misclicks == 0 && sim.ChatOpened == 0 && pause == "" ? "OK    " : "FEHLER", c.Name, p.Canvas, c.Canvas, p.Mode,
                    p.Plan == null ? 0 : p.Plan.Strokes.Count, 100.0 * wrong / Math.Max(1, cells), error / Math.Max(1, cells), blank / Math.Max(1, cells),
                    sim.Misclicks, sim.ChatOpened, sim.Ms / 60000, p.Plan == null ? 0 : p.Plan.Estimate(12, 150, c.Fast).TotalMinutes, pause, p.Info, sim.Lost, p.Plan == null ? "-" : p.Plan.Cols + "x" + p.Plan.Rows, 100.0 * p.LeftOver / Math.Max(1, cells), p.FixTime / 1000, sim.smallest);
            }
        }

        static double Difference(Color a, Color b) { return (Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B)) / 3.0; }
    }
}
