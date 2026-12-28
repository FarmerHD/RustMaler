using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace RustMaler
{
    // Wie Rust dazu gebracht wird, eine Linie zu ziehen. Wird vor dem Malen ausprobiert.
    enum LineMode { Umschalt, UmschaltLangsam, Ziehen, Schritte, NurPunkte }

    // Letztes Schild: Wird dasselbe noch mal bemalt, entfällt das Vermessen
    class Memory
    {
        public Rectangle Outline, Canvas;
        public double PixelsPerSize;
        public int Frame, Recipe; // zuletzt gemessenes Tempo
    }

    class Painter
    {
        class Cancelled : Exception { public Cancelled(string message) : base(message) { } }

        public IInput Input;
        // Größe auf dem Bildschirm, Lücken im Schild, echte Bildpunkte des Schilds. null = nur Leinwand suchen
        public Func<Size, bool[], Size, Plan> MakePlan;
        public Rectangle Canvas;
        public bool FindCanvas = true;
        public int Delay = 12, ColorDelay = 150;
        public bool Fast = true; // Tempo selbst messen, Bekanntes nicht neu suchen
        public string LogFolder, Version = "";

        public volatile Plan Plan;
        public volatile int Done;
        public volatile bool Paused, Stop, Running, Found, Fixing;
        public volatile string Info = "";
        public LineMode Mode = LineMode.NurPunkte;
        public Size Texture;     // Auflösung des Schilds in Bildpunkten, gemessen

        readonly List<string> log = new List<string>();
        EditorLayout layout;
        Rectangle stage;
        bool[] offStage;         // Bildpunkte neben dem Schild, bezogen auf stage
        bool[,] cracks;          // Zellen, auf denen keine Farbe hält
        bool wide;               // breite Pinsel mit mehr Reserve, ein Fehler träfe eine große Fläche
        double slower = 1;       // Wiederholungen laufen langsamer
        int sincePainted, sinceLost, tooFast;
        public int FirstTry;     // Striche, die beim ersten Versuch angekommen sind
        public int LeftOver = -1; // falsche Stellen nach dem ersten Durchgang
        public double FixTime;
        bool verify = true, useEnter;
        int frame;               // schnellste zuverlässige Pause je Schritt, 0 = noch nicht gemessen
        bool pauseAfter = true;  // auch nach dem Loslassen warten

        public Memory Known = new Memory();
        double pixelsPerSize;    // Bildschirm-Pixel je 1.00 SIZE

        public void Run()
        {
            Running = true;
            try
            {
                Input.Begin();
                layout = new EditorLayout(Input.Client());
                stage = layout.Stage;
                Log("Version " + Version + ", Fenster " + Input.Client());
                Info = "Wähle den Pinsel ...";
                SelectBrush(Brush.Eckig);
                TypeInto(layout.SpacingField, "0.1");
                TypeInto(layout.OpacityField, "1");

                Info = "Suche die Leinwand ...";
                FindOutline();
                if (FindCanvas)
                {
                    FindEdges();
                    Found = true;
                }
                Log("Leinwand " + Canvas);
                if (MakePlan == null) { Info = string.Format("Leinwand gefunden: {0} x {1} Pixel.", Canvas.Width, Canvas.Height); return; }

                Info = "Messe die Pinselgröße ...";
                if (Fast && Canvas == Known.Canvas && Known.PixelsPerSize > 0) { pixelsPerSize = Known.PixelsPerSize; Log("Pinselgröße bekannt"); }
                else MeasureSize();
                Known.Canvas = Canvas;
                Known.PixelsPerSize = pixelsPerSize;
                Log(string.Format("SIZE 1.00 = {0:0.00} px", pixelsPerSize));
                Info = "Berechne das Bild ...";
                Texture = GuessTexture();
                Log("Bildpunkte des Schilds " + Texture);
                Plan = MakePlan(Canvas.Size, OffCanvas(), Texture);
                cracks = new bool[Plan.Cols, Plan.Rows];
                Log(string.Format("Plan {0}x{1}, {2} Farben, {3} Striche, dünnster Strich SIZE {4}", Plan.Cols, Plan.Rows, Plan.Colors.Length, Plan.Strokes.Count, SizeFor(new Stroke { Size = 1 })));
                if (Fast)
                {
                    Info = "Messe das Tempo ...";
                    FindSpeed();
                }
                if (frame == 0 && Plan.Strokes.Any(s => s.X1 != s.X2 || s.Y1 != s.Y2))
                {
                    Info = "Teste, wie Rust Linien zieht ...";
                    FindLineMode();
                }
                if (Plan.Background != null)
                {
                    Info = "Male den Hintergrund ...";
                    FillBackground(Plan.Background.Value);
                }
                PaintAll(Plan.Strokes, true);
                Log(string.Format("{0} von {1} Strichen kamen beim ersten Versuch an", FirstTry, Plan.Strokes.Count));
                var start = Input.Now;
                FixGaps();
                FixTime = Input.Now - start;
                Log(string.Format("Nachgebessert in {0:0} s", FixTime / 1000));
                Info = "Fertig! In Rust jetzt auf SAVE CHANGES klicken.";
            }
            catch (Cancelled ex) { Info = ex.Message; }
            catch (Exception ex) { Info = "Fehler: " + ex.Message; Log(ex.ToString()); }
            finally
            {
                Input.Button(false);
                Input.Key(0x10, false);
                Input.Key(0x11, false);
                Log(Info);
                SaveLog();
                Running = false;
            }
        }

        #region Protokoll

        void Log(string text) { log.Add(DateTime.Now.ToString("HH:mm:ss.fff ") + text); SaveLog(); }

        void SaveLog()
        {
            if (LogFolder == null) return;
            try { File.WriteAllLines(Path.Combine(LogFolder, MakePlan == null ? "protokoll-leinwand.txt" : "protokoll.txt"), log); } catch (Exception) { }
        }

        // Bild vom Editor zum Nachsehen, bleibt auf diesem PC
        void SavePicture()
        {
            if (LogFolder == null) return;
            try { using (var bmp = Input.Grab(Input.Client())) bmp.Save(Path.Combine(LogFolder, "protokoll.png"), ImageFormat.Png); } catch (Exception) { }
        }

        Cancelled Failure(string message)
        {
            SavePicture();
            return new Cancelled(message);
        }

        #endregion

        #region Malen

        const int BatchSize = 30;

        // Malt in kleinen Gruppen und prüft nach jeder, ob alle Striche angekommen sind. Fehlende kommen sofort
        // noch mal dran, und das Tempo passt sich an, falls das Spiel gerade langsamer läuft.
        void PaintAll(List<Stroke> strokes, bool count, double deadline = double.MaxValue)
        {
            var color = -1;
            var brush = Brush.Eckig;
            var size = -1f;
            int[] before = null;
            for (var i = 0; i < strokes.Count;)
            {
                var s = strokes[i];
                var batch = strokes.Skip(i).Take(BatchSize).TakeWhile(o => o.Color == s.Color && o.Brush == s.Brush && o.Size == s.Size).ToList();
                var todo = batch;
                for (var round = 0; round < 3 && todo.Count > 0; round++)
                {
                    foreach (var stroke in todo)
                    {
                        if (Check()) { color = -1; size = -1; before = null; } // nach einer Pause alles neu einstellen
                        if (Input.Now > deadline) return;
                        if (size < 0 || s.Brush != brush) { SelectBrush(s.Brush); brush = s.Brush; }
                        if (s.Size != size) { TypeSize(SizeFor(s)); size = s.Size; }
                        if (s.Color != color) { SetColor(Plan.Colors[s.Color]); color = s.Color; }
                        if (before == null) before = Look(Canvas);
                        Paint(stroke);
                    }
                    var after = Look(Canvas);
                    var missing = Missing(todo, before, after, round == 2);
                    // Wiederholen hilft hier nicht, also nicht weiter Zeit verlieren
                    if (round == 1 && missing.Count > 2 && missing.Count > todo.Count * 0.8) round = 2;
                    if (round == 0) Adapt(todo.Count, missing.Count);
                    if (round == 0 && count) FirstTry += todo.Count - missing.Count;
                    todo = missing;
                    // Fast alles weg? Dann stimmt eher die Einstellung nicht als das Tempo
                    if (todo.Count > 2 && todo.Count > batch.Count / 2) { size = -1; color = -1; }
                    // Bei der Wiederholung mehr Zeit lassen
                    slower = todo.Count > 0 ? 1.4 + 0.4 * round : 1;
                    if (todo.Count == 0 || round == 2) before = after;
                }
                slower = 1;
                i += batch.Count;
                if (count) Done = i;
            }
        }

        // Welche Striche sind nicht auf dem Schild gelandet?
        List<Stroke> Missing(List<Stroke> strokes, int[] before, int[] after, bool giveUp)
        {
            Func<int, int, int> at = (x, y) => (Y(y) - Canvas.Top) * Canvas.Width + X(x) - Canvas.Left;
            // Breite Striche auf ganzer Breite prüfen, sonst fiele ein zu dünner Pinsel nicht auf
            Func<Stroke, IEnumerable<Point>> cells = s =>
            {
                var h = s.Brush == Brush.Eckig ? (int)s.Size / 2 : 0;
                return from x in Enumerable.Range(s.X1 - h, s.X2 - s.X1 + 1 + 2 * h)
                       from y in Enumerable.Range(s.Y1 - h, s.Y2 - s.Y1 + 1 + 2 * h)
                       where x >= 0 && y >= 0 && x < Plan.Cols && y < Plan.Rows select new Point(x, y);
            };
            // So sieht die Farbe auf dem Schild aus: Mittelwert der Stellen, an denen sich etwas geändert hat
            var fresh = strokes.SelectMany(cells).Select(c => at(c.X, c.Y)).Where(p => Distance(before[p], after[p]) > 20).Select(p => after[p]).ToList();
            var known = fresh.Count > 0;
            var c0 = Plan.Colors[strokes[0].Color];
            var look = !known ? c0.ToArgb() : Color.FromArgb(Middle(fresh, 16), Middle(fresh, 8), Middle(fresh, 0)).ToArgb();

            var result = new List<Stroke>();
            foreach (var s in strokes)
            {
                // Weiche und raue Pinsel decken nicht jede Stelle, dort zählt die Umgebung
                var reach = s.Brush == Brush.Eckig ? 0 : Math.Max(1, (int)(SizeFor(s) * pixelsPerSize / 3));
                var failed = new List<Point>();
                var total = 0;
                foreach (var c in cells(s))
                {
                    if (cracks[c.X, c.Y]) continue;
                    total++;
                    var samples = Samples(c.X, c.Y);
                    var ok = samples.Count(p => Distance(after[p], look) <= (known ? 40 : 150) || reach == 0 && Distance(before[p], after[p]) > 20) >= Math.Min(2, samples.Length);
                    for (var dy = -reach; reach > 0 && dy <= reach && !ok; dy++)
                        for (var dx = -reach; dx <= reach && !ok; dx++)
                        {
                            int px = X(c.X) - Canvas.Left + dx, py = Y(c.Y) - Canvas.Top + dy;
                            if (px < 0 || py < 0 || px >= Canvas.Width || py >= Canvas.Height) continue;
                            ok = Distance(before[py * Canvas.Width + px], after[py * Canvas.Width + px]) > 20;
                        }
                    if (!ok) failed.Add(c);
                }
                if (failed.Count == 0 || failed.Count < total * 0.25) continue;
                result.Add(s);
                // Dreimal vergeblich: dann ist es eine Fuge oder ein Riss im Holz
                if (giveUp) foreach (var c in failed) cracks[c.X, c.Y] = true;
            }
            return result;
        }

        // Mitte und vier Ecken einer Zelle. Eine Ritze im Holz trifft davon nie alle.
        int[] Samples(int col, int row)
        {
            int cx = X(col) - Canvas.Left, cy = Y(row) - Canvas.Top;
            var pitch = Math.Min(Canvas.Width / (double)Plan.Cols, Canvas.Height / (double)Plan.Rows);
            var o = pitch < 2.5 ? 0 : Math.Max(1, (int)(pitch / 3.5));
            if (o == 0) return new[] { cy * Canvas.Width + cx };
            return new[] { new Point(0, 0), new Point(-o, -o), new Point(o, -o), new Point(-o, o), new Point(o, o) }
                .Select(p => new Point(cx + p.X, cy + p.Y))
                .Where(p => p.X >= 0 && p.Y >= 0 && p.X < Canvas.Width && p.Y < Canvas.Height)
                .Select(p => p.Y * Canvas.Width + p.X).ToArray();
        }

        static int Middle(List<int> pixels, int shift) { return pixels.Select(p => p >> shift & 255).OrderBy(v => v).ElementAt(pixels.Count / 2); }

        // Einzelne Aussetzer kosten nur eine Wiederholung. Erst wenn viel verloren geht, lohnt es sich, langsamer
        // zu werden. Läuft es sauber, wieder schneller.
        void Adapt(int painted, int lost)
        {
            sincePainted += painted;
            sinceLost += lost;
            var bad = sinceLost > sincePainted * 0.12;
            if (sincePainted < (bad && sinceLost >= 5 ? 10 : 50)) return;
            var old = frame > 0 ? frame : Delay;
            var now = old;
            if (bad) { tooFast = Math.Max(tooFast, old); now = Math.Max(old, Math.Min(slowest, old * 6 / 5 + 1)); }
            else if (frame > 0 && sinceLost <= sincePainted * 0.04 && old - 1 > tooFast) now = old - 1;
            if (now != old) Log(string.Format("{0} von {1} Strichen verloren, Tempo jetzt {2} ms", sinceLost, sincePainted, now));
            if (frame > 0) frame = now; else Delay = now;
            sincePainted = sinceLost = 0;
        }

        // Vergleicht das Schild mit dem Plan und malt nach, was fehlt
        void FixGaps()
        {
            Fixing = true;
            var tries = new int[Plan.Cols, Plan.Rows];
            var deadline = Input.Now + 55000; // höchstens eine Minute
            var normal = Delay;
            Delay = Math.Max(20, Delay * 2); // beim Nachbessern lieber langsam und sicher
            if (frame > 0) { frame += 6; pauseAfter = true; }
            for (var round = 1; round <= 3; round++)
            {
                Info = "Prüfe das Ergebnis ...";
                if (Check()) { SelectBrush(Brush.Eckig); }
                var bad = FindGaps(tries);
                if (LeftOver < 0) LeftOver = bad.Cast<int>().Count(c => c >= 0);
                // Farben mit den meisten Fehlern zuerst, falls die Zeit nicht reicht
                var strokes = Planner.Repair(bad, Plan).GroupBy(s => s.Color).OrderByDescending(g => g.Count()).SelectMany(g => g).ToList();
                if (Fast && strokes.Count < 5) strokes.Clear(); // fällt nicht auf
                Log(string.Format("Prüfung {0}: {1} Stellen, {2} Striche", round, bad.Cast<int>().Count(c => c >= 0), strokes.Count));
                if (strokes.Count == 0 || Input.Now > deadline) break;
                Info = string.Format("Bessere {0} Stellen nach ...", strokes.Count);
                PaintAll(strokes, false, deadline);
            }
            Delay = normal;
        }

        int[,] FindGaps(int[,] tries)
        {
            var screen = Look(Canvas);
            int cols = Plan.Cols, rows = Plan.Rows;
            var shown = new int[cols, rows][];
            var groups = Plan.Colors.Select(c => new List<int[]>()).ToArray();
            for (var y = 0; y < rows; y++)
                for (var x = 0; x < cols; x++)
                {
                    var p = screen[(Y(y) - Canvas.Top) * Canvas.Width + X(x) - Canvas.Left];
                    shown[x, y] = new[] { p >> 16 & 255, p >> 8 & 255, p & 255 };
                    if (Plan.Cells[x, y] >= 0) groups[Plan.Cells[x, y]].Add(shown[x, y]);
                }

            // Das Licht im Editor verfälscht die Farben. Je Kanal eine Gerade von Soll zu Angezeigt bestimmen.
            var slope = new double[3];
            var offset = new double[3];
            for (var k = 0; k < 3; k++)
            {
                double n = 0, sx = 0, sy = 0, sxx = 0, sxy = 0;
                for (var i = 0; i < groups.Length; i++)
                {
                    if (groups[i].Count < 8) continue;
                    var c = Plan.Colors[i];
                    double x = k == 0 ? c.R : k == 1 ? c.G : c.B;
                    double y = groups[i].Select(g => g[k]).OrderBy(v => v).ElementAt(groups[i].Count / 2);
                    n++; sx += x; sy += y; sxx += x * x; sxy += x * y;
                }
                var spread = n * sxx - sx * sx;
                slope[k] = spread > 100 ? Math.Max(0.5, Math.Min(1.3, (n * sxy - sx * sy) / spread)) : 1;
                offset[k] = n > 0 ? (sy - slope[k] * sx) / n : 0;
            }
            Func<int[], Color, double> distance = (s, c) => Math.Abs(s[0] - slope[0] * c.R - offset[0])
                + Math.Abs(s[1] - slope[1] * c.G - offset[1]) + Math.Abs(s[2] - slope[2] * c.B - offset[2]);

            // Gemalte Stile dürfen gröber abweichen, dort gehören Übergänge dazu
            var limit = Plan.Look == null ? 60 : 130;
            var bad = new int[cols, rows];
            for (var y = 0; y < rows; y++)
                for (var x = 0; x < cols; x++)
                {
                    bad[x, y] = -1;
                    var want = Plan.Cells[x, y];
                    // Zweimal vergeblich: dann ist es eine Fuge oder ein Riss im Holz
                    if (want < 0 || cracks[x, y] || tries[x, y] >= 2) continue;
                    var samples = Samples(x, y);
                    if (samples.Count(p => distance(new[] { screen[p] >> 16 & 255, screen[p] >> 8 & 255, screen[p] & 255 }, Plan.Colors[want]) < limit) >= Math.Min(2, samples.Length)) continue;
                    bad[x, y] = want;
                    tries[x, y]++;
                }
            return bad;
        }

        // Genau die eingestellte SIZE, breite Striche entsprechend mehr. Rust malt mit weichem Rand
        // etwas breiter, deshalb bleiben zwischen den Zeilen keine Lücken.
        double SizeFor(Stroke s) { return s.Size * Math.Max(1, Math.Round(Texture.Width / (double)Plan.Cols)); }

        void Paint(Stroke s)
        {
            wide = s.Size > 1.5f;
            var from = new Point(X(s.X1), Y(s.Y1));
            if (s.X1 == s.X2 && s.Y1 == s.Y2) { Dot(from); return; }
            if (Mode != LineMode.NurPunkte) { Line(from, new Point(X(s.X2), Y(s.Y2)), Mode); return; }
            // Breite Pinsel brauchen nicht auf jede Zelle einen Klick
            var step = s.Brush == Brush.Eckig ? Math.Max(1, (int)s.Size) : 1;
            for (var x = s.X1; x < s.X2 + step; x += step)
                for (var y = s.Y1; y < s.Y2 + step; y += step)
                    if (step > 1) { StopIfAsked(); Dot(new Point(X(Math.Min(x, s.X2)), Y(Math.Min(y, s.Y2)))); }
                    else if (Plan.Cells[x, y] == s.Color) { StopIfAsked(); Dot(new Point(X(x), Y(y))); }
        }

        int X(int col) { return Canvas.Left + (int)((col + 0.5) * Canvas.Width / Plan.Cols); }
        int Y(int row) { return Canvas.Top + (int)((row + 0.5) * Canvas.Height / Plan.Rows); }

        void Dot(Point p)
        {
            Input.Move(p.X, p.Y);
            Input.Wait(Settle);
            Input.Button(true);
            Input.Wait(frame > 0 ? Step : Hold);
            Input.Button(false);
            if (frame == 0) Input.Wait(Delay);
            else if (pauseAfter) Input.Wait(Step);
        }

        int Step { get { return (int)(frame * slower * (wide ? 1.5 : 1)); } }

        // Rust muss die neue Mausposition ein Bild lang gesehen haben, bevor geklickt wird, sonst geht der Strich verloren
        int Settle { get { return frame > 0 ? Step : (int)(Math.Max(18, Delay) * slower); } }

        // So lange muss eine Taste mindestens gedrückt sein, damit Rust sie in einem Bild sieht (60 FPS = 17 ms)
        int Hold { get { return (int)(Math.Max(18, Delay * 3 / 2) * slower); } }

        // Rust malt die Linie erst beim Loslassen der Maustaste, und nur wenn Umschalt dann noch gedrückt ist.
        // Deshalb Umschalt immer deutlich nach der Maustaste loslassen.
        void Line(Point from, Point to, LineMode mode)
        {
            if (frame > 0)
            {
                Input.Move(from.X, from.Y);
                Input.Wait(Step);
                Input.Button(true);
                Input.Wait(Step);
                Input.Key(0x10, true);
                if (recipe != 1) Input.Wait(Step); // Umschalt kurz vor der Bewegung
                Input.Move(to.X, to.Y);
                Input.Wait(Step);
                Input.Button(false);
                Input.Wait(Step);
                Input.Key(0x10, false);
                if (recipe != 0) Input.Wait(Step);
                return;
            }
            var wait = Math.Max(Hold, mode == LineMode.UmschaltLangsam ? 45 : 20);
            var shift = mode == LineMode.Umschalt || mode == LineMode.UmschaltLangsam;
            Input.Move(from.X, from.Y);
            Input.Wait(Settle);
            Input.Button(true);
            Input.Wait(wait);
            if (shift) { Input.Key(0x10, true); Input.Wait(wait); }
            if (mode == LineMode.Schritte)
            {
                var length = Math.Max(Math.Abs(to.X - from.X), Math.Abs(to.Y - from.Y));
                for (var i = 6; i < length; i += 6)
                {
                    Input.Move(from.X + (to.X - from.X) * i / length, from.Y + (to.Y - from.Y) * i / length);
                    Input.Wait(17);
                }
            }
            Input.Move(to.X, to.Y);
            Input.Wait(wait);
            Input.Button(false);
            Input.Wait(wait);
            if (shift) { Input.Key(0x10, false); Input.Wait(wait); }
        }

        // Wie die Linie gezogen wird: 0 = Umschalt vor der Bewegung, 1 = dafür Pause danach, 2 = beides
        int recipe, slowest = 45;
        double bestShare;
        int bestFrame, bestRecipe;

        // Malt Probestriche in steigendem Tempo und nimmt das schnellste, bei dem (fast) alle ankommen
        void FindSpeed()
        {
            TypeSize(3);
            pauseAfter = false;
            recipe = Known.Recipe;
            // Beim zweiten Bild reicht eine Probe
            if (Known.Frame == 0 || !SpeedWorks(Known.Frame))
            {
                for (recipe = 0; ; recipe++)
                {
                    if (recipe > 2)
                    {
                        // Nichts klappt immer. Dann das Beste davon, Fehlendes holt die laufende Kontrolle nach.
                        frame = bestShare >= 0.5 ? bestFrame : 0;
                        recipe = bestRecipe;
                        break;
                    }
                    if (SpeedWorks(17))
                    {
                        if (SpeedWorks(9)) { if (!SpeedWorks(6)) frame = 9; }
                        else if (!SpeedWorks(13)) frame = 17;
                        break;
                    }
                    if (SpeedWorks(26) || recipe == 2 && SpeedWorks(40)) break;
                }
            }
            if (frame == 0) return;
            Known.Frame = frame;
            Known.Recipe = recipe;
            frame += 1 + frame / 10; // Reserve, falls die FPS schwanken
            slowest = frame * 2;
            Mode = LineMode.Umschalt;
            Log("Tempo " + frame + " ms je Schritt, Art " + recipe);
        }

        Color probeColor;

        bool SpeedWorks(int ms)
        {
            StopIfDisturbed();
            // Jeder Versuch in einer anderen Farbe, sonst sähe man ihn auf den Strichen davor nicht
            probeColor = probeColor == Color.Magenta ? Color.Lime : Color.Magenta;
            SetColor(probeColor);
            frame = ms;
            // Ohne Hintergrund nur wenige Probestriche, denn die müssen alle wieder zurückgenommen werden
            var n = Plan.Background == null ? 2 : Math.Max(3, Math.Min(9, Canvas.Height * 7 / 10 / 16));
            int left = Canvas.Left + Canvas.Width / 5, right = Canvas.Left + Canvas.Width * 3 / 5, dot = Canvas.Left + Canvas.Width * 4 / 5;
            int gap = Canvas.Height * 7 / 10 / n, top = Canvas.Top + Canvas.Height * 3 / 20 + gap / 2;
            var before = Look(Canvas);
            for (var i = 0; i < n; i++)
            {
                Line(new Point(left, top + i * gap), new Point(right, top + i * gap), LineMode.Umschalt);
                Dot(new Point(dot, top + i * gap));
            }
            var after = Look(Canvas);

            int lines = 0, dots = 0, changed = 0, joined = 0;
            Func<int, int, bool> hit = (x, y) =>
            {
                for (var row = -2; row <= 2; row++)
                {
                    var p = (y + row - Canvas.Top) * Canvas.Width + x - Canvas.Left;
                    if (Differs(before[p], after[p])) return true;
                }
                return false;
            };
            for (var i = 0; i < n; i++)
            {
                if (Enumerable.Range(left, right - left).Count(x => hit(x, top + i * gap)) >= (right - left) * 0.95) lines++;
                if (Enumerable.Range(dot - 2, 5).Any(x => hit(x, top + i * gap))) dots++;
                if (hit((right + dot) / 2, top + i * gap)) joined++; // Linie und Punkt sind verbunden, das darf nicht sein
            }
            for (var p = 0; p < before.Length; p++) if (Differs(before[p], after[p])) changed++;
            // Deutlich mehr Farbe als erwartet heißt: Rust hat Striche miteinander verbunden
            var expected = n * ((right - left + 8) * 9 + 9 * 9);
            // Der Hintergrund deckt die Probestriche gleich zu, sonst zurücknehmen
            if (Plan.Background == null)
                for (var i = 0; i < 2 * n && Look(Canvas).Where((c, p) => Differs(before[p], c)).Any(); i++) Click(layout.Undo);
            Log(string.Format("Art {0}, {1} ms: {2}/{4} Linien, {3}/{4} Punkte, {5} verbunden, Farbe {6} von höchstens {7}", recipe, ms, lines, dots, n, joined, changed, expected * 3 / 2));
            var share = (lines + dots - 2.0 * joined) / (2 * n);
            if (share > bestShare && lines >= n / 2) { bestShare = share; bestFrame = ms; bestRecipe = recipe; }
            // Einzelne dürfen fehlen: ein Punkt kann auf einer Ritze liegen, und Nachmalen ist billiger als langsamer malen
            var spare = n > 5 ? 1 : 0;
            return lines >= n - spare && dots >= n - 2 * spare && joined == 0 && changed <= expected * 3 / 2;
        }

        // Zieht mit jeder Methode eine Probelinie und nimmt die erste, die lückenlos ankommt
        void FindLineMode()
        {
            var y = Canvas.Top + Canvas.Height / 2;
            var from = new Point(Canvas.Left + Canvas.Width / 4, y);
            var to = new Point(Canvas.Left + Canvas.Width * 3 / 4, y);
            TypeSize(3);
            SetColor(ContrastTo(Pixel(from)));
            foreach (var mode in new[] { LineMode.Umschalt, LineMode.UmschaltLangsam, LineMode.Ziehen, LineMode.Schritte })
            {
                StopIfDisturbed();
                var area = new Rectangle(from.X, y - 4, to.X - from.X, 9);
                var before = Look(area);
                Line(from, to, mode);
                var after = Look(area);
                Click(layout.Undo);
                var hit = 0;
                for (var x = 0; x < area.Width; x++)
                    for (var row = 0; row < area.Height; row++)
                        if (Differs(before[row * area.Width + x], after[row * area.Width + x])) { hit++; break; }
                Log(string.Format("Linie {0}: {1} von {2} Spalten bemalt", mode, hit, area.Width));
                if (hit < area.Width * 0.95) continue;
                Mode = mode;
                return;
            }
            Mode = LineMode.NurPunkte;
            SavePicture();
        }

        // Größtmöglicher Pinsel, ein paar überlappende Klicks
        void FillBackground(Color color)
        {
            TypeSize(100);
            var width = 100 * pixelsPerSize;
            Log("Hintergrundpinsel " + (int)width + " px");
            SetColor(color);
            var half = Math.Max(1, (int)(width * 0.42));
            var points = (from y in Positions(Canvas.Height, half) from x in Positions(Canvas.Width, half)
                          select OnSign(new Point(Canvas.Left + x, Canvas.Top + y))).ToList();
            for (var round = 0; round < 3 && points.Count > 0; round++)
            {
                foreach (var p in points)
                {
                    if (Check()) { SelectBrush(Brush.Eckig); TypeSize(100); SetColor(color); }
                    Click(p);
                }
                // Ein verlorener Klick wäre hier ein riesiges Loch, also gleich nachsehen
                var after = Look(Canvas);
                var sample = after.Where((c, n) => n % 97 == 0).ToList();
                var shown = Color.FromArgb(Middle(sample, 16), Middle(sample, 8), Middle(sample, 0)).ToArgb();
                points = points.Where(p =>
                {
                    int wrong = 0, all = 0;
                    for (var y = Math.Max(Canvas.Top, p.Y - half); y < Math.Min(Canvas.Bottom, p.Y + half); y += 2)
                        for (var x = Math.Max(Canvas.Left, p.X - half); x < Math.Min(Canvas.Right, p.X + half); x += 2)
                        {
                            all++;
                            if (Distance(after[(y - Canvas.Top) * Canvas.Width + x - Canvas.Left], shown) > 40) wrong++;
                        }
                    return wrong > all * 0.1;
                }).ToList();
                if (points.Count > 0) Log(points.Count + " Hintergrundklicks kamen nicht an");
            }
        }

        static IEnumerable<int> Positions(int length, int half)
        {
            if (length <= 2 * half) return new[] { length / 2 };
            var n = (int)Math.Ceiling((length - 2 * half) / (2.0 * half)) + 1;
            return Enumerable.Range(0, n).Select(i => half + (int)Math.Round(i * (length - 2.0 * half) / (n - 1)));
        }

        // Nächster Punkt, der nicht in einer Kerbe liegt
        Point OnSign(Point p)
        {
            for (var r = 0; r < 40; r += 2)
                foreach (var q in new[] { new Point(p.X + r, p.Y), new Point(p.X - r, p.Y), new Point(p.X, p.Y + r), new Point(p.X, p.Y - r) })
                    if (Canvas.Contains(q) && !IsOff(q.X, q.Y)) return q;
            return p;
        }

        #endregion

        #region Pause und Stopp

        // Bricht bei Stopp ab und wartet bei Pause. true = es gab eine Pause.
        bool Check()
        {
            StopIfAsked();
            var why = Input.Disturbed();
            if (why != null) Pause(why);
            if (!Paused) return false;
            WaitForResume();
            return true;
        }

        void StopIfAsked() { if (Stop) throw new Cancelled("Gestoppt."); }

        void StopIfDisturbed()
        {
            StopIfAsked();
            var why = Input.Disturbed();
            if (why != null) throw new Cancelled("Abgebrochen: " + why + ".");
        }

        void Pause(string why) { Log("Pause: " + why); Info = "Pause: " + why; Paused = true; }

        void WaitForResume()
        {
            while (Paused && !Stop) Thread.Sleep(30);
            StopIfAsked();
            Input.Begin();
        }

        #endregion

        #region Werkzeug, Größe und Farbe

        void Click(Point p)
        {
            // Knöpfe und Felder brauchen Reserve, ein verlorener Klick wäre hier teuer
            var wait = Math.Max(30, frame * 7 / 4);
            Input.Move(p.X, p.Y);
            Input.Wait(wait);
            Input.Button(true);
            Input.Wait(wait);
            Input.Button(false);
            Input.Wait(wait);
        }

        void Tap(byte vk)
        {
            Input.Key(vk, true);
            Input.Wait(12);
            Input.Key(vk, false);
            Input.Wait(12);
        }

        // Feld anklicken, alles markieren, tippen. Bestätigt wird mit einem Klick auf die Überschrift,
        // denn Enter kann in Rust den Chat öffnen.
        void TypeInto(Point field, string text, bool quick = false)
        {
            Click(field);
            Input.Wait(quick ? 20 : 60);
            Input.Key(0x11, true);
            Tap((byte)'A');
            Input.Key(0x11, false);
            Input.Wait(12);
            foreach (var ch in text)
            {
                var vk = ch == '.' ? (byte)0xBE : (byte)ch; // 0xBE = Punkt-Taste
                if (!quick) { Tap(vk); continue; }
                Input.Key(vk, true);
                Input.Wait(4);
                Input.Key(vk, false);
                Input.Wait(4);
            }
            if (useEnter && field != layout.HexField) Tap(0x0D);
            Click(layout.Neutral);
            if (!quick) Input.Wait(60);
        }

        // Stellt auch vom Radierer oder der Pipette auf den Pinsel um
        void SelectBrush(Brush brush)
        {
            for (var attempt = 0; ; attempt++)
            {
                Click(layout.BrushTool);
                Click(layout.BrushShape(brush));
                Input.Wait(120);
                var c = Pixel(layout.BrushToolEdge);
                if (!verify || c.G > c.R + 15 && c.G > c.B + 30) return;
                Log("Pinsel-Knopf nicht grün: " + c);
                if (attempt < 1) continue;
                SavePicture();
                Pause("Schild-Editor nicht erkannt. Schild offen und UI-Skalierung 1.0? F9 malt trotzdem weiter");
                WaitForResume();
                verify = false;
            }
        }

        void SetColor(Color c)
        {
            for (var attempt = 0; ; attempt++)
            {
                // Der erste Versuch ist schnell. Das Farbfeld zeigt, ob er geklappt hat, sonst noch mal in Ruhe.
                TypeInto(layout.HexField, string.Format("{0:X2}{1:X2}{2:X2}", c.R, c.G, c.B), Fast && verify && attempt == 0);
                var shown = Pixel(layout.Swatch);
                for (var waited = 0; waited < Math.Max(200, ColorDelay) && !(verify && Near(shown, c, 14)); waited += 10)
                {
                    Input.Wait(10);
                    shown = Pixel(layout.Swatch);
                }
                if (!verify || Near(shown, c, 14)) return;
                Log("Farbe " + c + " angezeigt als " + shown);
                if (attempt < 2) continue;
                SavePicture();
                Pause("Farbe kam nicht an. Ist der Chat offen? F9 malt trotzdem weiter");
                WaitForResume();
                verify = false;
            }
        }

        void TypeSize(double value)
        {
            var text = Math.Max(1, Math.Min(100, value)).ToString("0.##", CultureInfo.InvariantCulture);
            // Die Zahl im Feld muss sich ändern und bei gleichem Wert so aussehen wie beim letzten Mal
            var f = new Rectangle(layout.SizeField.X - 18, layout.SizeField.Y - 7, 36, 14);
            var before = Look(f);
            if (!Same(before, Look(f)))
            {
                // Eine Anzeige (z. B. FPS) liegt über dem Feld und flackert: nicht ablesen, sicherheitshalber zweimal tippen
                TypeInto(layout.SizeField, text);
                TypeInto(layout.SizeField, text);
                sizeText = text;
                return;
            }
            int[] last = null;
            for (var attempt = 0; attempt < 3; attempt++)
            {
                TypeInto(layout.SizeField, text);
                var now = Look(f);
                int[] seen;
                var ok = sizePictures.TryGetValue(text, out seen) ? Same(now, seen) : text == sizeText || !Same(now, before);
                // Zweimal dasselbe Bild nach dem Tippen: dann sieht die Zahl eben so aus
                if (ok || attempt > 0 && Same(now, last)) { sizePictures[text] = now; break; }
                last = now;
                Log("SIZE " + text + " kam nicht an, noch mal");
            }
            sizeText = text;
        }

        readonly Dictionary<string, int[]> sizePictures = new Dictionary<string, int[]>();
        string sizeText;

        static bool Same(int[] a, int[] b)
        {
            var other = 0;
            for (var i = 0; i < a.Length; i++) if (Distance(a[i], b[i]) > 90) other++;
            return other < 3;
        }

        // Wie viele Pixel eine SIZE auf dem Bildschirm ergibt, hängt vom Schild ab: zwei Probepunkte messen
        void MeasureSize()
        {
            for (var attempt = 0; attempt < 2; attempt++)
            {
                TypeSize(40);
                var large = DotWidth();
                TypeSize(4);
                var small = DotWidth();
                Log(string.Format("SIZE 40 = {0} px, SIZE 4 = {1} px", large, small));
                if (small > 0 && large >= small * 1.4)
                {
                    // Der Unterschied zählt: so fällt der weiche Rand der Punkte aus der Rechnung.
                    // Ragt der große Punkt über das Schild, bleibt nur der kleine.
                    pixelsPerSize = large < Math.Max(Canvas.Width, Canvas.Height) * 0.9 ? (large - small) / 36.0 : small / 4.0;
                    return;
                }
                useEnter = true; // Klick hat die Eingabe nicht übernommen, einmal mit Enter versuchen
            }
            throw Failure("SIZE ließ sich in Rust nicht einstellen. Schick mir protokoll.txt und protokoll.png.");
        }

        // SIZE 1 entspricht etwa einem Bildpunkt des Schilds, feiner lässt sich nicht malen
        Size GuessTexture() { return new Size((int)Math.Round(Canvas.Width / pixelsPerSize), (int)Math.Round(Canvas.Height / pixelsPerSize)); }

        // Malraster: ein Kästchen ist so breit wie der dünnste Strich, angegeben als SIZE in Rust.
        // Vor der ersten Messung (texture leer) wird mit dem üblichen Wert für ein Holzschild gerechnet.
        public static Size Grid(Size canvas, Size texture, int size)
        {
            if (texture.IsEmpty) texture = new Size((int)(canvas.Width / 1.93), (int)(canvas.Height / 1.93));
            return new Size(Math.Max(1, (int)Math.Round(texture.Width / (double)size)), Math.Max(1, (int)Math.Round(texture.Height / (double)size)));
        }

        // Breite eines Probepunkts in der Leinwandmitte, danach rückgängig gemacht
        int DotWidth()
        {
            var center = OnSign(new Point(Canvas.Left + Canvas.Width / 2, Canvas.Top + Canvas.Height / 2));
            SetColor(ContrastTo(Pixel(center)));
            StopIfDisturbed();
            var before = Look(Canvas);
            Click(center);
            var after = Look(Canvas);
            if (!before.SequenceEqual(after)) Click(layout.Undo);
            // Außenmaße des Punkts, denn eine Ritze mitten durch würde beim Zählen fehlen
            int l = Canvas.Width, r = -1, o = Canvas.Height, u = -1;
            for (var y = 0; y < Canvas.Height; y++)
                for (var x = 0; x < Canvas.Width; x++)
                {
                    if (!Differs(before[y * Canvas.Width + x], after[y * Canvas.Width + x])) continue;
                    l = Math.Min(l, x); r = Math.Max(r, x); o = Math.Min(o, y); u = Math.Max(u, y);
                }
            return r < 0 ? 0 : Math.Max(r - l, u - o) + 1;
        }

        #endregion

        #region Leinwand finden

        // Der Editor-Hintergrund ist einfarbig. Alles, was vom Rand aus darüber erreichbar ist, gehört nicht zum Schild.
        void FindOutline()
        {
            var pixels = Look(stage);
            int w = stage.Width, h = stage.Height;
            var samples = new[] { 5 * w + 5, 5 * w + w - 6, h / 2 * w + 5, h / 2 * w + w - 6, h / 3 * w + 5, h / 3 * w + w - 6 };
            var back = Color.FromArgb(samples.Select(i => pixels[i]).GroupBy(c => c).OrderByDescending(g => g.Count()).First().Key);
            Log("Editor-Hintergrund " + back);

            offStage = new bool[w * h];
            var queue = new Queue<int>();
            Action<int> visit = i =>
            {
                if (offStage[i] || !Near(Color.FromArgb(pixels[i]), back, 14)) return;
                offStage[i] = true;
                queue.Enqueue(i);
            };
            for (var x = 0; x < w; x++) { visit(x); visit((h - 1) * w + x); }
            for (var y = 0; y < h; y++) { visit(y * w); visit(y * w + w - 1); }
            while (queue.Count > 0)
            {
                int i = queue.Dequeue(), x = i % w, y = i / w;
                if (x > 0) visit(i - 1);
                if (x < w - 1) visit(i + 1);
                if (y > 0) visit(i - w);
                if (y < h - 1) visit(i + w);
            }

            // Schwarze Umrisslinie (1-2 Pixel) gehört auch nicht zur Malfläche
            for (var round = 0; round < 2; round++)
            {
                var old = (bool[])offStage.Clone();
                for (var y = 1; y < h - 1; y++)
                    for (var x = 1; x < w - 1; x++)
                    {
                        var i = y * w + x;
                        if (!old[i] && (old[i - 1] || old[i + 1] || old[i - w] || old[i + w])) offStage[i] = true;
                    }
            }
        }

        bool IsOff(int x, int y) { return !stage.Contains(x, y) || offStage[(y - stage.Top) * stage.Width + x - stage.Left]; }

        // Vom Umriss des Schilds zur Malfläche: Klicks testen, wo Farbe haftet (Rahmen nehmen keine an)
        void FindEdges()
        {
            var center = layout.StageCenter;
            if (IsOff(center.X, center.Y)) throw Failure("Kein Schild in der Bildmitte gefunden. Bitte von Hand einmessen.");
            var outer = Outline(center);
            Log("Umriss " + outer);
            if (Fast && outer == Known.Outline && !Known.Canvas.IsEmpty)
            {
                Canvas = Known.Canvas;
                return;
            }
            Known.Outline = Known.Canvas = Rectangle.Empty;
            Known.PixelsPerSize = 0;

            TypeSize(6);
            SetColor(ContrastTo(Pixel(center)));
            if (!Sticks(center)) throw Failure("Der Probeklick hat nichts gemalt. Schick mir protokoll.txt und protokoll.png.");
            var left = Edge(center, -1, 0, center.X - outer.Left);
            var right = Edge(center, 1, 0, outer.Right - 1 - center.X);
            var top = Edge(center, 0, -1, center.Y - outer.Top);
            var bottom = Edge(center, 0, 1, outer.Bottom - 1 - center.Y);
            Canvas = Rectangle.FromLTRB(center.X - left, center.Y - top, center.X + right + 1, center.Y + bottom + 1);
            if (Canvas.Width < 30 || Canvas.Height < 30) throw Failure("Leinwand nicht gefunden. Bitte von Hand einmessen.");
            Known.Outline = outer;
            Known.Canvas = Canvas; // immer zusammen merken, sonst passt die Leinwand nicht zum Umriss
        }

        // Zusammenhängende Fläche um die Mitte (Chat und andere Anzeigen zählen so nicht mit)
        Rectangle Outline(Point start)
        {
            int w = stage.Width, h = stage.Height, l = w, t = h, r = 0, b = 0;
            var seen = new bool[w * h];
            var queue = new Queue<int>();
            Action<int> visit = i => { if (!seen[i] && !offStage[i]) { seen[i] = true; queue.Enqueue(i); } };
            visit((start.Y - stage.Top) * w + start.X - stage.Left);
            while (queue.Count > 0)
            {
                int i = queue.Dequeue(), x = i % w, y = i / w;
                l = Math.Min(l, x); r = Math.Max(r, x); t = Math.Min(t, y); b = Math.Max(b, y);
                if (x > 0) visit(i - 1);
                if (x < w - 1) visit(i + 1);
                if (y > 0) visit(i - w);
                if (y < h - 1) visit(i + w);
            }
            return Rectangle.FromLTRB(stage.Left + l, stage.Top + t, stage.Left + r + 1, stage.Top + b + 1);
        }

        int Edge(Point c, int dx, int dy, int outer)
        {
            // Kerben am Rand überspringen, ohne die Ausdehnung zu verkleinern
            var probe = outer - 2;
            while (probe > 0 && IsOff(c.X + dx * probe, c.Y + dy * probe)) probe--;
            if (Sticks(new Point(c.X + dx * probe, c.Y + dy * probe))) return outer;
            // Meist fehlt nur ein schmaler Rand: von außen in wachsenden Schritten nach innen
            int inside = 0, outside = probe;
            for (var back = 4; back < probe; back *= 2)
            {
                if (Sticks(new Point(c.X + dx * (probe - back), c.Y + dy * (probe - back)))) { inside = probe - back; break; }
                outside = probe - back;
            }
            while (outside - inside > 1)
            {
                var mid = (inside + outside) / 2;
                if (Sticks(new Point(c.X + dx * mid, c.Y + dy * mid))) inside = mid; else outside = mid;
            }
            return inside;
        }

        bool Sticks(Point p)
        {
            StopIfDisturbed();
            var area = Rectangle.Intersect(new Rectangle(p.X - 12, p.Y - 12, 25, 25), stage);
            var before = Look(area);
            Click(p);
            var after = Look(area);
            var changed = 0;
            for (var i = 0; i < before.Length; i++) if (Differs(before[i], after[i])) changed++;
            // Nur zurücknehmen, was wirklich gemalt wurde, sonst träfe es den Schritt davor
            if (changed > 0) Click(layout.Undo);
            return changed >= 4;
        }

        bool[] OffCanvas()
        {
            var off = new bool[Canvas.Width * Canvas.Height];
            for (var y = 0; y < Canvas.Height; y++)
                for (var x = 0; x < Canvas.Width; x++) off[y * Canvas.Width + x] = IsOff(Canvas.Left + x, Canvas.Top + y);
            return off;
        }

        // Kerben auf das Malraster übertragen, entscheidend ist die Zellmitte (dorthin wird geklickt)
        public static bool[] Shrink(bool[] off, Size size, int cols, int rows)
        {
            if (off == null) return null;
            var result = new bool[cols * rows];
            for (var y = 0; y < rows; y++)
                for (var x = 0; x < cols; x++)
                    result[y * cols + x] = off[(int)((y + 0.5) * size.Height / rows) * size.Width + (int)((x + 0.5) * size.Width / cols)];
            return result;
        }

        #endregion

        #region Bildschirm lesen

        // Bildschirminhalt mit zur Seite gelegter Maus
        int[] Look(Rectangle area)
        {
            Input.Move(layout.Neutral.X, layout.Neutral.Y);
            Input.Wait(Fast ? 80 : 130);
            using (var bmp = Input.Grab(area))
            {
                var data = bmp.LockBits(new Rectangle(Point.Empty, bmp.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
                var pixels = new int[bmp.Width * bmp.Height];
                Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
                bmp.UnlockBits(data);
                return pixels;
            }
        }

        Color Pixel(Point p)
        {
            using (var bmp = Input.Grab(new Rectangle(p.X, p.Y, 1, 1))) return bmp.GetPixel(0, 0);
        }

        static Color ContrastTo(Color c) { return c.R > 150 && c.B > 150 && c.G < 100 ? Color.Lime : Color.Magenta; }

        static bool Near(Color a, Color b, int tolerance)
        {
            return Math.Abs(a.R - b.R) <= tolerance && Math.Abs(a.G - b.G) <= tolerance && Math.Abs(a.B - b.B) <= tolerance;
        }

        static int Distance(int a, int b)
        {
            return Math.Abs((a >> 16 & 255) - (b >> 16 & 255)) + Math.Abs((a >> 8 & 255) - (b >> 8 & 255)) + Math.Abs((a & 255) - (b & 255));
        }

        static bool Differs(int a, int b) { return Distance(a, b) > 60; }

        #endregion
    }
}
