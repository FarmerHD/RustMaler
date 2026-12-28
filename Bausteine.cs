using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace RustMaler
{
    static class Theme
    {
        public static readonly Color Back = Color.FromArgb(23, 22, 21), Card = Color.FromArgb(34, 32, 30), Field = Color.FromArgb(49, 46, 43),
            FieldHover = Color.FromArgb(62, 58, 54), Text = Color.FromArgb(236, 229, 220), Muted = Color.FromArgb(158, 149, 139),
            Accent = Color.FromArgb(205, 65, 43), AccentHover = Color.FromArgb(225, 84, 60), Green = Color.FromArgb(136, 171, 78);
        public static readonly Font Normal = new Font("Segoe UI", 9.5f), Small = new Font("Segoe UI", 8.5f),
            Bold = new Font("Segoe UI Semibold", 9.5f), Head = new Font("Segoe UI Semibold", 8.5f), Big = new Font("Segoe UI Semibold", 13f),
            Logo = new Font("Segoe UI Black", 17f);

        public static GraphicsPath Round(RectangleF r, float radius)
        {
            var d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            var p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void FillRound(Graphics g, Color c, RectangleF r, float radius)
        {
            if (r.Width < 1 || r.Height < 1) return;
            using (var path = Round(r, radius))
            using (var b = new SolidBrush(c)) g.FillPath(b, path);
        }

        public static void Write(Graphics g, string text, Font font, Color color, Rectangle r, TextFormatFlags flags)
        {
            TextRenderer.DrawText(g, text, font, r, color, flags | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }
    }

    abstract class Element : Control
    {
        protected bool Hover;

        protected Element()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Font = Theme.Normal;
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseEnter(EventArgs e) { Hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { Hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent == null ? Theme.Back : Parent.BackColor);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Draw(e.Graphics);
        }

        protected abstract void Draw(Graphics g);
    }

    class FlatButton : Element
    {
        public bool Primary;
        public FlatButton(string text, bool primary) { Text = text; Primary = primary; }

        protected override void Draw(Graphics g)
        {
            var c = Primary ? (Hover ? Theme.AccentHover : Theme.Accent) : (Hover ? Theme.FieldHover : Theme.Field);
            Theme.FillRound(g, c, new RectangleF(0, 0, Width - 1, Height - 1), 7);
            Theme.Write(g, Text, Theme.Bold, Primary ? Color.White : Theme.Text, ClientRectangle, TextFormatFlags.HorizontalCenter);
        }
    }

    class Slider : Element
    {
        readonly int min, max;
        readonly string label, unit;
        int value;
        public event Action Changed;

        public Slider(string label, string unit, int min, int max, int value)
        {
            this.label = label; this.unit = unit; this.min = min; this.max = max; this.value = value;
            SetStyle(ControlStyles.Selectable, true);
        }

        public int Value
        {
            get { return value; }
            set
            {
                var v = Math.Max(min, Math.Min(max, value));
                if (v == this.value) return;
                this.value = v;
                Invalidate();
                if (Changed != null) Changed();
            }
        }

        // Quadratisch, damit kleine Werte fein einstellbar sind
        void SetFromMouse(int x)
        {
            var t = Math.Max(0, Math.Min(1, (x - 7) / (double)(Width - 14)));
            Value = min + (int)Math.Round((max - min) * t * t);
        }

        protected override void OnMouseDown(MouseEventArgs e) { Focus(); if (e.Button == MouseButtons.Left) SetFromMouse(e.X); base.OnMouseDown(e); }
        protected override void OnMouseMove(MouseEventArgs e) { if (e.Button == MouseButtons.Left) SetFromMouse(e.X); base.OnMouseMove(e); }
        protected override void OnMouseWheel(MouseEventArgs e) { Value += Math.Sign(e.Delta); base.OnMouseWheel(e); }
        protected override bool IsInputKey(Keys key) { return key == Keys.Left || key == Keys.Right || base.IsInputKey(key); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Left) Value--;
            if (e.KeyCode == Keys.Right) Value++;
            base.OnKeyDown(e);
        }

        protected override void Draw(Graphics g)
        {
            Theme.Write(g, label, Theme.Normal, Enabled ? Theme.Text : Theme.Muted, new Rectangle(0, 0, Width - 60, 20), TextFormatFlags.Left | TextFormatFlags.NoPadding);
            Theme.Write(g, Enabled ? value + unit : "auto", Theme.Bold, Enabled ? Theme.Text : Theme.Muted, new Rectangle(Width - 80, 0, 80, 20), TextFormatFlags.Right | TextFormatFlags.NoPadding);
            var accent = Enabled ? Theme.Accent : Theme.FieldHover;
            var x = 7 + (float)Math.Sqrt((value - min) / (double)(max - min)) * (Width - 14);
            Theme.FillRound(g, Theme.Field, new RectangleF(0, 27, Width - 1, 6), 3);
            Theme.FillRound(g, accent, new RectangleF(0, 27, x, 6), 3);
            using (var b = new SolidBrush(!Enabled ? Theme.Muted : Hover || Focused ? Color.White : Theme.Text)) g.FillEllipse(b, x - 7, 23, 14, 14);
        }
    }

    class Toggle : Element
    {
        bool on;
        public event Action Changed;
        public Toggle(string text, bool on) { Text = text; this.on = on; }

        public bool Checked
        {
            get { return on; }
            set { if (on == value) return; on = value; Invalidate(); if (Changed != null) Changed(); }
        }

        protected override void OnClick(EventArgs e) { Checked = !Checked; base.OnClick(e); }

        protected override void Draw(Graphics g)
        {
            Theme.Write(g, Text, Theme.Normal, Theme.Text, new Rectangle(0, 0, Width - 46, Height), TextFormatFlags.Left | TextFormatFlags.NoPadding);
            var y = (Height - 20) / 2f;
            Theme.FillRound(g, on ? Theme.Accent : Hover ? Theme.FieldHover : Theme.Field, new RectangleF(Width - 39, y, 38, 20), 10);
            using (var b = new SolidBrush(on ? Color.White : Theme.Muted)) g.FillEllipse(b, on ? Width - 18 : Width - 36, y + 3, 14, 14);
        }
    }

    class Segments : Element
    {
        readonly string[] items;
        int index;
        public event Action Changed;
        public Segments(params string[] items) { this.items = items; }

        public int Index
        {
            get { return index; }
            set { if (index == value || value < 0 || value >= items.Length) return; index = value; Invalidate(); if (Changed != null) Changed(); }
        }

        protected override void OnMouseDown(MouseEventArgs e) { Index = e.X * items.Length / Math.Max(1, Width); base.OnMouseDown(e); }

        protected override void Draw(Graphics g)
        {
            Theme.FillRound(g, Theme.Field, new RectangleF(0, 0, Width - 1, Height - 1), 7);
            var w = (Width - 1) / (float)items.Length;
            Theme.FillRound(g, Theme.Accent, new RectangleF(index * w + 2, 2, w - 4, Height - 5), 5);
            for (var i = 0; i < items.Length; i++)
                Theme.Write(g, items[i], Theme.Bold, i == index ? Color.White : Theme.Muted, new Rectangle((int)(i * w), 0, (int)w, Height), TextFormatFlags.HorizontalCenter);
        }
    }

    // Hintergrundfarbe: durchgestrichenes Feld = keine, letztes Feld = eigene Farbe
    class ColorPicker : Element
    {
        static readonly Color[] Presets = { Color.White, Color.Black, Color.FromArgb(128, 128, 128), Color.FromArgb(205, 65, 43),
            Color.FromArgb(240, 180, 40), Color.FromArgb(70, 140, 70), Color.FromArgb(40, 90, 160) };
        Color? selected = Color.White;
        Color custom = Color.FromArgb(245, 225, 190);
        int over = -1;
        public event Action Changed;

        int Count { get { return Presets.Length + 2; } }

        public Color? Selected
        {
            get { return selected; }
            set
            {
                selected = value;
                if (value != null && !Presets.Any(p => p.ToArgb() == value.Value.ToArgb())) custom = value.Value;
                Invalidate();
                if (Changed != null) Changed();
            }
        }

        int At(int x) { return Math.Max(0, Math.Min(Count - 1, x * Count / Math.Max(1, Width))); }
        protected override void OnMouseMove(MouseEventArgs e) { if (over != At(e.X)) { over = At(e.X); Invalidate(); } base.OnMouseMove(e); }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            var i = At(e.X);
            if (i == 0) Selected = null;
            else if (i <= Presets.Length) Selected = Presets[i - 1];
            else
                using (var d = new ColorDialog { Color = custom, FullOpen = true })
                    if (d.ShowDialog(FindForm()) == DialogResult.OK) Selected = Color.FromArgb(d.Color.R, d.Color.G, d.Color.B);
            base.OnMouseClick(e);
        }

        protected override void Draw(Graphics g)
        {
            var w = Width / (float)Count;
            var s = Math.Min(w - 6, Height - 6);
            for (var i = 0; i < Count; i++)
            {
                var r = new RectangleF(i * w + (w - s) / 2, (Height - s) / 2, s, s);
                var isCustom = i == Count - 1;
                var c = i == 0 ? Theme.Field : isCustom ? custom : Presets[i - 1];
                var active = i == 0 ? selected == null : selected != null && selected.Value.ToArgb() == c.ToArgb();
                if (active) Theme.FillRound(g, Theme.Accent, RectangleF.Inflate(r, 3, 3), 8);
                else if (Hover && over == i) Theme.FillRound(g, Theme.FieldHover, RectangleF.Inflate(r, 3, 3), 8);
                Theme.FillRound(g, c, r, 6);
                if (i == 0) using (var p = new Pen(Theme.Muted, 2)) g.DrawLine(p, r.X + 7, r.Bottom - 7, r.Right - 7, r.Y + 7);
                if (isCustom) Theme.Write(g, "+", Theme.Bold, c.GetBrightness() > 0.5 ? Color.Black : Color.White, Rectangle.Round(r), TextFormatFlags.HorizontalCenter);
            }
        }
    }

    // Karte mit abgerundeten Ecken und kleiner Überschrift
    class Card : Panel
    {
        readonly string title;
        public Card(string title)
        {
            this.title = title;
            DoubleBuffered = true;
            ResizeRedraw = true;
            BackColor = Theme.Card;
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(Theme.Back);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.FillRound(e.Graphics, Theme.Card, new RectangleF(0, 0, Width - 1, Height - 1), 10);
            if (title != null) Theme.Write(e.Graphics, title, Theme.Head, Theme.Muted, new Rectangle(14, 8, Width - 28, 18), TextFormatFlags.Left | TextFormatFlags.NoPadding);
        }
    }

    // Vorschau auf einem Holzschild, darunter die verwendeten Farben
    class Preview : Element
    {
        public Bitmap Image;
        public Size CanvasSize = new Size(640, 360);
        public Color[] Colors = new Color[0];
        public Preview() { Cursor = Cursors.Default; }

        protected override void Draw(Graphics g)
        {
            var area = new Rectangle(24, 24, Width - 48, Height - 48 - 40);
            if (area.Width < 20 || area.Height < 20) return;
            var scale = Math.Min((area.Width - 28) / (float)CanvasSize.Width, (area.Height - 28) / (float)CanvasSize.Height);
            float w = CanvasSize.Width * scale, h = CanvasSize.Height * scale;
            var r = new RectangleF(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h);

            Theme.FillRound(g, Color.FromArgb(74, 53, 36), RectangleF.Inflate(r, 14, 14), 5);
            using (var wood = new SolidBrush(Color.FromArgb(122, 92, 63))) g.FillRectangle(wood, r);
            using (var line = new Pen(Color.FromArgb(105, 77, 51), 2))
                for (var i = 1; i < 5; i++) g.DrawLine(line, r.X, r.Y + r.Height * i / 5, r.Right, r.Y + r.Height * i / 5);

            if (Image != null)
            {
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(Image, r);
            }
            else Theme.Write(g, "Bild hier reinziehen oder klicken", Theme.Big, Theme.Text, Rectangle.Round(r), TextFormatFlags.HorizontalCenter);

            if (Colors.Length == 0) return;
            var step = Math.Min(22f, (Width - 48) / (float)Colors.Length);
            var x = (Width - step * Colors.Length) / 2;
            for (var i = 0; i < Colors.Length; i++) Theme.FillRound(g, Colors[i], new RectangleF(x + i * step + 1, Height - 38, step - 2, 18), 4);
        }
    }

    class StatusBar : Element
    {
        public double Progress;
        public string Title = "", Detail = "";
        public Color Light = Theme.Muted;
        public StatusBar() { Cursor = Cursors.Default; }

        public void Show(string title, string detail, double progress, Color light)
        {
            if (title == Title && detail == Detail && Math.Abs(progress - Progress) < 0.0005 && light == Light) return;
            Title = title; Detail = detail; Progress = progress; Light = light;
            Invalidate();
        }

        protected override void Draw(Graphics g)
        {
            using (var b = new SolidBrush(Light)) g.FillEllipse(b, 18, 20, 12, 12);
            Theme.Write(g, Title, Theme.Big, Theme.Text, new Rectangle(42, 10, Width - 60, 30), TextFormatFlags.Left | TextFormatFlags.NoPadding);
            Theme.Write(g, Detail, Theme.Normal, Theme.Muted, new Rectangle(42, 38, Width - 60, 20), TextFormatFlags.Left | TextFormatFlags.NoPadding);
            Theme.FillRound(g, Theme.Field, new RectangleF(18, 66, Width - 37, 8), 4);
            if (Progress > 0) Theme.FillRound(g, Theme.Accent, new RectangleF(18, 66, (float)Math.Max(8, (Width - 37) * Math.Min(1, Progress)), 8), 4);
        }
    }
}
