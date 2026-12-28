using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace RustMaler
{
    class MainForm : Form
    {
        const int Side = 330, Pad = 14;

        static readonly string[] Steps =
        {
            "Maus auf die Ecke OBEN LINKS der Malfläche, dann F8",
            "Maus auf die Ecke UNTEN RECHTS der Malfläche, dann F8"
        };

        readonly Preview preview = new Preview();
        readonly StatusBar status = new StatusBar();
        readonly Segments fit = new Segments("Ganz", "Füllen", "Strecken");
        readonly Slider cell = new Slider("Dünnster Strich (SIZE in Rust)", "", 1, 10, 2), colors = new Slider("Farben", "", 2, 64, 24),
            delay = new Slider("Tempo: Pause je Schritt", " ms", 1, 100, 12), colorDelay = new Slider("Pause beim Farbwechsel", " ms", 20, 1000, 150);
        readonly Toggle dither = new Toggle("Dithering (nur Pixel-Stil)", false), auto = new Toggle("Leinwand automatisch finden", true),
            test = new Toggle("Nur Testmuster malen", false), fast = new Toggle("So schnell wie möglich", true);
        readonly Segments style = new Segments("Pixel", "Gemalt", "Rau");
        readonly ColorPicker background = new ColorPicker();
        readonly System.Windows.Forms.Timer tick = new System.Windows.Forms.Timer(), debounce = new System.Windows.Forms.Timer();
        readonly Dictionary<Keys, bool> held = new Dictionary<Keys, bool>();
        readonly Stopwatch watch = new Stopwatch();
        readonly string settingsFile, versionFile, imageFile;
        readonly string version;
        DateTime nextVersionCheck;
        bool restarting;

        Bitmap image;
        Plan plan, shown;
        Painter painter;
        Rectangle canvas;
        readonly Memory known = new Memory();
        Size texture; // Bildpunkte des zuletzt gemessenen Schilds
        Point corner;
        int step = -1;
        string message = "Zieh ein Bild ins Fenster";
        Color light = Theme.Muted;

        public MainForm(string folder)
        {
            settingsFile = Path.Combine(folder, "einstellungen.txt");
            versionFile = Path.Combine(folder, "version.txt");
            imageFile = Path.Combine(folder, "letztes-bild.txt");
            version = ReadText(versionFile);
            Text = "RustMaler";
            BackColor = Theme.Back;
            Font = Theme.Normal;
            ClientSize = new Size(1120, 858);
            MinimumSize = new Size(900, 897);
            StartPosition = FormStartPosition.CenterScreen;
            AllowDrop = true;
            KeyPreview = true;
            DoubleBuffered = true;

            BuildLayout();
            LoadSettings();

            debounce.Interval = 200;
            debounce.Tick += (s, e) => { debounce.Stop(); Replan(); };
            foreach (var x in new[] { cell, colors, delay, colorDelay }) x.Changed += Changed;
            foreach (var x in new[] { dither, auto, test, fast }) x.Changed += Changed;
            fit.Changed += Changed;
            style.Changed += Changed;
            background.Changed += Changed;

            DragEnter += (s, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
            DragDrop += (s, e) => LoadImage(((string[])e.Data.GetData(DataFormats.FileDrop))[0]);
            KeyDown += (s, e) =>
            {
                if (!e.Control || e.KeyCode != Keys.V || !Clipboard.ContainsImage()) return;
                var file = Path.Combine(folder, "zwischenablage.png");
                using (var clip = Clipboard.GetImage()) clip.Save(file, System.Drawing.Imaging.ImageFormat.Png);
                LoadImage(file);
                e.SuppressKeyPress = true;
            };
            FormClosing += (s, e) =>
            {
                if (painter != null) painter.Stop = true;
                for (var i = 0; i < 100 && painter != null && painter.Running; i++) Thread.Sleep(20);
                SaveSettings();
            };

            tick.Interval = 25;
            tick.Tick += (s, e) => Tick();
            tick.Start();
            ShowStatus();

            var last = ReadText(imageFile);
            if (last != "" && File.Exists(last)) LoadImage(last);
        }

        static string ReadText(string file) { try { return File.Exists(file) ? File.ReadAllText(file).Trim() : ""; } catch (Exception) { return ""; } }

        // Nach einem Neustart im Hintergrund nicht vor das Spiel drängeln
        protected override bool ShowWithoutActivation { get { return Environment.GetEnvironmentVariable("RUSTMALER_LEISE") == "1"; } }

        // Liegt eine neuere Version im Ordner? Dann selbst neu starten, aber nie beim Malen.
        void CheckVersion()
        {
            if (restarting || version == "" || step >= 0 || DateTime.Now < nextVersionCheck) return;
            nextVersionCheck = DateTime.Now.AddSeconds(2);
            var now = ReadText(versionFile);
            var starter = Path.Combine(Path.GetDirectoryName(settingsFile), "RustMaler starten.cmd");
            if (now == "" || now == version || !File.Exists(starter)) return;
            restarting = true;
            SaveSettings();
            Say("Neue Version, starte neu ...", Theme.Green);
            var info = new ProcessStartInfo(starter) { UseShellExecute = false, CreateNoWindow = true };
            info.EnvironmentVariables["RUSTMALER_LEISE"] = Native.GetForegroundWindow() == Handle ? "0" : "1";
            try { Process.Start(info); } catch (Exception ex) { Say("Neustart ging nicht: " + ex.Message, Theme.Accent); }
        }

        #region Aufbau

        void BuildLayout()
        {
            const AnchorStyles right = AnchorStyles.Top | AnchorStyles.Right;
            int w = ClientSize.Width, h = ClientSize.Height, x = w - Side - Pad, top = 62;

            var left = new Card(null) { Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right };
            left.SetBounds(Pad, top, x - 2 * Pad, h - top - 92 - 2 * Pad);
            preview.SetBounds(6, 6, left.Width - 12, left.Height - 12);
            preview.Anchor = left.Anchor;
            preview.Click += (s, e) => OpenImage();
            preview.Cursor = Cursors.Hand;
            left.Controls.Add(preview);
            Controls.Add(left);

            var y = top;
            var card = AddCard("BILD", x, ref y, 112);
            var open = new FlatButton("Bild öffnen", true);
            open.Click += (s, e) => OpenImage();
            Put(card, open, 32, 32);
            Put(card, fit, 70, 32);

            card = AddCard("HINTERGRUND", x, ref y, 74);
            Put(card, background, 30, 36);

            card = AddCard("MALSTIL", x, ref y, 194);
            Put(card, style, 32, 32);
            Put(card, cell, 72, 40);
            Put(card, colors, 116, 40);
            Put(card, dither, 160, 26);

            card = AddCard("LEINWAND", x, ref y, 108);
            Put(card, auto, 30, 26);
            var manual = new FlatButton("Von Hand einmessen", false);
            manual.Click += (s, e) =>
            {
                if (painter != null) return;
                auto.Checked = false;
                step = 0;
                Say(Steps[0], Theme.Accent);
            };
            Put(card, manual, 64, 32);

            card = AddCard("TEMPO", x, ref y, 186);
            Put(card, fast, 30, 26);
            Put(card, delay, 62, 40);
            Put(card, colorDelay, 106, 40);
            Put(card, test, 150, 26);
            Action lockSliders = () => delay.Enabled = colorDelay.Enabled = !fast.Checked;
            fast.Changed += lockSliders;
            lockSliders();

            foreach (Control c in Controls) if (c is Card && c != left) c.Anchor = right;

            var bottom = new Card(null) { Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right };
            bottom.SetBounds(Pad, h - 92 - Pad, w - 2 * Pad, 92);
            status.SetBounds(4, 4, bottom.Width - 8, 84);
            status.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            bottom.Controls.Add(status);
            Controls.Add(bottom);
        }

        Card AddCard(string title, int x, ref int y, int height)
        {
            var card = new Card(title);
            card.SetBounds(x, y, Side, height);
            Controls.Add(card);
            y += height + 3;
            return card;
        }

        static void Put(Card card, Control c, int y, int height)
        {
            c.SetBounds(14, y, Side - 28, height);
            card.Controls.Add(c);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Theme.Write(e.Graphics, "RUST", Theme.Logo, Theme.Accent, new Rectangle(Pad, 12, 75, 40), TextFormatFlags.Left | TextFormatFlags.NoPadding);
            Theme.Write(e.Graphics, "MALER", Theme.Logo, Theme.Text, new Rectangle(Pad + 64, 12, 120, 40), TextFormatFlags.Left | TextFormatFlags.NoPadding);
            if (version != "") Theme.Write(e.Graphics, "Version " + version, Theme.Normal, Theme.Muted, new Rectangle(Pad + 160, 18, 200, 26), TextFormatFlags.Left);
            var x = ClientSize.Width - Pad;
            foreach (var key in new[] { "F10|Stopp", "F9|Malen / Pause", "F8|Leinwand suchen" })
            {
                var parts = key.Split('|');
                var width = TextRenderer.MeasureText(parts[1], Theme.Normal).Width + 4;
                x -= width;
                Theme.Write(e.Graphics, parts[1], Theme.Normal, Theme.Muted, new Rectangle(x, 18, width, 26), TextFormatFlags.Left);
                x -= 38;
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                Theme.FillRound(e.Graphics, Theme.Field, new RectangleF(x, 19, 34, 24), 5);
                Theme.Write(e.Graphics, parts[0], Theme.Bold, Theme.Text, new Rectangle(x, 19, 34, 24), TextFormatFlags.HorizontalCenter);
                x -= 14;
            }
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); Invalidate(); }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            var dark = 1;
            try { Native.DwmSetWindowAttribute(Handle, 20, ref dark, 4); } catch (Exception) { }
        }

        void Say(string text, Color color)
        {
            message = text;
            light = color;
            ShowStatus();
        }

        void ShowStatus()
        {
            var detail = plan == null ? "PNG oder JPG, auch mit Strg+V aus der Zwischenablage" : string.Format("{0} x {1} Punkte   ·   {2} Farben   ·   {3:N0} Striche   ·   etwa {4}{5}",
                plan.Cols, plan.Rows, plan.Colors.Length, plan.Strokes.Count, Duration(plan.Estimate(delay.Value, colorDelay.Value, fast.Checked)),
                canvas.IsEmpty ? "   (Beispielgröße, Leinwand noch nicht gefunden)" : "");
            status.Show(message, detail, 0, light);
        }

        static string Duration(TimeSpan t) { return t.TotalMinutes < 1 ? "1 Minute" : string.Format("{0:0} Minuten", Math.Ceiling(t.TotalMinutes)); }

        #endregion

        #region Bild und Plan

        void OpenImage()
        {
            using (var d = new OpenFileDialog { Filter = "Bilder|*.png;*.jpg;*.jpeg;*.bmp;*.gif" })
                if (d.ShowDialog(this) == DialogResult.OK) LoadImage(d.FileName);
        }

        public void LoadImage(string path)
        {
            try
            {
                using (var stream = new MemoryStream(File.ReadAllBytes(path)))
                using (var bmp = new Bitmap(stream)) SetImage(new Bitmap(bmp));
                try { File.WriteAllText(imageFile, path); } catch (Exception) { }
            }
            catch (Exception) { Say("Das Bild ist nicht lesbar. PNG und JPG gehen, WebP nicht.", Theme.Accent); }
        }

        void SetImage(Bitmap bmp)
        {
            if (painter != null) { bmp.Dispose(); return; }
            if (image != null) image.Dispose();
            image = bmp;
            Replan();
            Ready();
        }

        void Ready()
        {
            if (plan != null) Say(auto.Checked || !canvas.IsEmpty ? "Bereit! Schild in Rust öffnen und F9 drücken" : "Leinwand noch einmessen", Theme.Green);
        }

        void Changed()
        {
            debounce.Stop();
            debounce.Start();
        }

        // Einstellungen werden hier festgehalten, damit der Mal-Thread nicht auf die Oberfläche zugreift
        Func<Size, bool[], Size, Plan> Maker()
        {
            var img = image;
            int c = cell.Value, n = colors.Value;
            var f = (Fit)fit.Index;
            var look = (Style)style.Index;
            bool d = dither.Checked, t = test.Checked, quick = fast.Checked;
            var bg = background.Selected;
            return (size, off, pixels) =>
            {
                var grid = Painter.Grid(size, pixels, c);
                int cols = grid.Width, rows = grid.Height;
                return t ? Planner.TestPattern(cols, rows) : Planner.FromImage(img, cols, rows, n, d, f, bg, look, Painter.Shrink(off, size, cols, rows), quick);
            };
        }

        void Replan()
        {
            if (painter != null) return;
            if (image == null && !test.Checked) { plan = null; ShowPlan(null); ShowStatus(); return; }
            Cursor = Cursors.WaitCursor;
            plan = Maker()(canvas.IsEmpty ? preview.CanvasSize : canvas.Size, null, texture);
            Cursor = Cursors.Default;
            ShowPlan(plan);
            if (step < 0) Ready();
        }

        void ShowPlan(Plan p)
        {
            shown = p;
            if (!canvas.IsEmpty) preview.CanvasSize = canvas.Size;
            var old = preview.Image;
            preview.Image = p == null ? null : p.Render(1);
            preview.Colors = p == null ? new Color[0] : p.Colors;
            if (old != null) old.Dispose();
            preview.Invalidate();
        }

        #endregion

        #region Tasten und Malen

        bool Pressed(Keys key)
        {
            var down = (Native.GetAsyncKeyState((int)key) & 0x8000) != 0;
            bool before;
            held.TryGetValue(key, out before);
            held[key] = down;
            return down && !before;
        }

        void Tick()
        {
            bool f8 = Pressed(Keys.F8), f9 = Pressed(Keys.F9), f10 = Pressed(Keys.F10);
            if (painter == null)
            {
                CheckVersion();
                if (restarting) return;
                if (f8 && step >= 0) CapturePoint();
                else if (f8) Start(false);
                else if (f9) Start(true);
                return;
            }

            if (painter.Found)
            {
                if (canvas != painter.Canvas) texture = Size.Empty; // gehört zu einem anderen Schild
                canvas = painter.Canvas;
            }
            if (!painter.Texture.IsEmpty) texture = painter.Texture;
            if (painter.Plan != null && painter.Plan != shown) { plan = painter.Plan; ShowPlan(plan); }

            if (!painter.Running)
            {
                var info = painter.Info;
                painter = null;
                SaveSettings();
                Replan();
                Say(info, info.StartsWith("Fertig") || info.StartsWith("Leinwand gefunden") ? Theme.Green : Theme.Accent);
                System.Media.SystemSounds.Asterisk.Play();
                return;
            }

            if (f10) painter.Stop = true;
            else if (f9)
            {
                if (!painter.Paused) painter.Info = "Pause";
                painter.Paused = !painter.Paused;
            }
            ShowProgress();
        }

        void ShowProgress()
        {
            int total = painter.Plan == null ? 0 : painter.Plan.Strokes.Count, done = painter.Done;
            var moving = done > 0 && !painter.Paused;
            if (moving && !watch.IsRunning) watch.Start();
            if (!moving && watch.IsRunning) watch.Stop();
            var progress = total == 0 ? 0 : done / (double)total;
            if (painter.Paused) { status.Show(painter.Info, "F9 weiter   ·   F10 Stopp", progress, Theme.Accent); return; }
            if (painter.Fixing) { status.Show(painter.Info, "Vergleiche Schild und Bild   ·   F9 Pause   ·   F10 Stopp", 1, Theme.Green); return; }
            if (done == 0) { status.Show(painter.Info, "Maus bitte nicht bewegen   ·   F10 Stopp", 0, Theme.Green); return; }
            var left = TimeSpan.FromSeconds(watch.Elapsed.TotalSeconds / done * (total - done));
            status.Show(string.Format("Male ... {0:0} %", Math.Floor(progress * 100)),
                string.Format("noch {0}:{1:00}   ·   Strich {2:N0} von {3:N0}   ·   F9 Pause   ·   F10 Stopp", (int)left.TotalMinutes, left.Seconds, done, total), progress, Theme.Green);
        }

        void CapturePoint()
        {
            Point p;
            Native.GetCursorPos(out p);
            if (step == 0)
            {
                corner = p;
                step = 1;
                System.Media.SystemSounds.Asterisk.Play();
                Say(Steps[1], Theme.Accent);
                return;
            }
            if (p.X - corner.X < 40 || p.Y - corner.Y < 40)
            {
                step = 0;
                Fail("Zu klein, noch mal: " + Steps[0]);
                return;
            }
            canvas = Rectangle.FromLTRB(corner.X, corner.Y, p.X, p.Y);
            texture = Size.Empty;
            step = -1;
            System.Media.SystemSounds.Asterisk.Play();
            SaveSettings();
            Replan();
            Say("Eingemessen. " + (plan == null ? "Jetzt ein Bild laden" : "F9 startet das Malen"), Theme.Green);
        }

        void Fail(string text)
        {
            Say(text, Theme.Accent);
            System.Media.SystemSounds.Hand.Play();
        }

        void Start(bool paint)
        {
            if (step >= 0) { Fail("Erst fertig einmessen: " + Steps[step]); return; }
            if (paint && image == null && !test.Checked) { Fail("Erst ein Bild laden"); return; }
            if (paint && !auto.Checked && canvas.IsEmpty) { Fail("Erst die Leinwand suchen (F8) oder von Hand einmessen"); return; }
            if (Native.GetForegroundWindow() == Handle) { Fail("Erst Rust nach vorne holen und das Schild öffnen"); return; }

            debounce.Stop();
            shown = null;
            watch.Reset();
            painter = new Painter
            {
                Input = new RealInput(), MakePlan = paint ? Maker() : null, FindCanvas = !paint || auto.Checked, Fast = fast.Checked, Known = known, Version = version, LogFolder = Path.GetDirectoryName(settingsFile), Canvas = canvas,
                Delay = delay.Value, ColorDelay = colorDelay.Value, Running = true
            };
            new Thread(painter.Run) { IsBackground = true }.Start();
        }

        #endregion

        #region Einstellungen

        void SaveSettings()
        {
            var bg = background.Selected;
            var lines = new Dictionary<string, int>
            {
                { "x", canvas.X }, { "y", canvas.Y }, { "breite", canvas.Width }, { "hoehe", canvas.Height },
                { "size", cell.Value }, { "farben", colors.Value }, { "pause", delay.Value }, { "farbpause", colorDelay.Value }, { "einpassen", fit.Index },
                { "dither", dither.Checked ? 1 : 0 }, { "auto", auto.Checked ? 1 : 0 }, { "schnell", fast.Checked ? 1 : 0 }, { "stil", style.Index }, { "punktex", texture.Width }, { "punktey", texture.Height }, { "hintergrund", bg == null ? -1 : bg.Value.ToArgb() & 0xFFFFFF }
            }.Select(p => p.Key + "=" + p.Value);
            try { File.WriteAllLines(settingsFile, lines); } catch (Exception) { }
        }

        void LoadSettings()
        {
            try
            {
                if (!File.Exists(settingsFile)) return;
                var v = File.ReadAllLines(settingsFile).Select(l => l.Split('=')).Where(p => p.Length == 2).ToDictionary(p => p[0], p => int.Parse(p[1]));
                if (!v.ContainsKey("stil")) return; // ältere Version: mit neuen Standardwerten starten
                canvas = new Rectangle(v["x"], v["y"], v["breite"], v["hoehe"]);
                // Ältere Versionen haben Bildschirm-Pixel gespeichert, etwa zwei je SIZE
                cell.Value = v.ContainsKey("size") ? v["size"] : (int)Math.Round(v["strich"] / 2.0);
                colors.Value = v["farben"];
                delay.Value = v["pause"];
                colorDelay.Value = v["farbpause"];
                fit.Index = v["einpassen"];
                dither.Checked = v["dither"] == 1;
                auto.Checked = v["auto"] == 1;
                style.Index = v["stil"];
                if (v.ContainsKey("schnell")) fast.Checked = v["schnell"] == 1;
                if (v.ContainsKey("punktex") && v.ContainsKey("size")) texture = new Size(v["punktex"], v["punktey"]);
                background.Selected = v["hintergrund"] < 0 ? (Color?)null : Color.FromArgb(255, Color.FromArgb(v["hintergrund"]));
            }
            catch (Exception) { canvas = Rectangle.Empty; }
        }

        #endregion
    }

    public static class Program
    {
        [STAThread]
        static int Main(string[] args) { return Start(AppDomain.CurrentDomain.BaseDirectory, args); }

        // Auch vom Startskript aufgerufen, deshalb kommt der Ordner von außen
        public static int Start(string folder, string[] args)
        {
            Native.SetProcessDPIAware();
            if (args.Length == 4 && args[0] == "--selbsttest") return SelfTest.Run(args[1], args[2], int.Parse(args[3]));
            Native.timeBeginPeriod(1);
            Application.EnableVisualStyles();
            CloseOlder();
            Application.Run(new MainForm(folder));
            return 0;
        }

        // Zwei offene Fenster würden beide auf F9 reagieren und gleichzeitig malen. Das ältere wird normal geschlossen.
        static void CloseOlder()
        {
            var own = Process.GetCurrentProcess().Id;
            foreach (var p in Process.GetProcesses())
                try
                {
                    if (p.Id == own || p.ProcessName != "powershell" && p.ProcessName != "RustMaler" || p.MainWindowTitle != "RustMaler") continue;
                    p.CloseMainWindow();
                    p.WaitForExit(4000);
                }
                catch (Exception) { }
        }
    }
}
