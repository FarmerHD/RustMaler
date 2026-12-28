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
    // Maus, Tastatur und Bildschirm, austauschbar für den Selbsttest
    interface IInput
    {
        void Begin();
        Rectangle Client();              // Spielfenster auf dem Bildschirm
        void Move(int x, int y);
        void Button(bool down);
        void Key(byte vk, bool down);
        void Wait(int ms);
        double Now { get; }              // Millisekunden seit dem Start
        Bitmap Grab(Rectangle area);
        string Disturbed();              // null = alles gut, sonst Grund für eine Pause
    }

    static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct Rect { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] public static extern bool GetCursorPos(out Point p);
        [DllImport("user32.dll")] public static extern void mouse_event(uint flags, int dx, int dy, uint data, UIntPtr extra);
        [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
        [DllImport("user32.dll")] public static extern uint MapVirtualKey(uint code, uint type);
        [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vk);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr window, out Rect rect);
        [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr window, ref Point p);
        [DllImport("winmm.dll")] public static extern uint timeBeginPeriod(uint ms);
        [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    }

    class RealInput : IInput
    {
        IntPtr window;
        Point expected;

        public void Begin()
        {
            window = Native.GetForegroundWindow();
            Native.GetCursorPos(out expected);
        }

        public Rectangle Client()
        {
            Native.Rect r;
            var origin = Point.Empty;
            Native.GetClientRect(window, out r);
            Native.ClientToScreen(window, ref origin);
            return new Rectangle(origin.X, origin.Y, r.Right, r.Bottom);
        }

        // Erst als echte Mausbewegung, dann pixelgenau nachgesetzt
        public void Move(int x, int y)
        {
            var v = System.Windows.Forms.SystemInformation.VirtualScreen;
            Native.mouse_event(0x1 | 0x8000 | 0x4000, (int)((x - v.X + 0.5) * 65536 / v.Width), (int)((y - v.Y + 0.5) * 65536 / v.Height), 0, UIntPtr.Zero);
            Native.SetCursorPos(x, y);
            expected = new Point(x, y);
        }

        public void Button(bool down) { Native.mouse_event(down ? 2u : 4u, 0, 0, 0, UIntPtr.Zero); }
        public void Key(byte vk, bool down) { Native.keybd_event(vk, (byte)Native.MapVirtualKey(vk, 0), down ? 0u : 2u, UIntPtr.Zero); }
        readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        public void Wait(int ms) { Thread.Sleep(ms); }
        public double Now { get { return clock.Elapsed.TotalMilliseconds; } }

        public Bitmap Grab(Rectangle area)
        {
            var bmp = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppRgb);
            using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(area.Location, Point.Empty, area.Size);
            return bmp;
        }

        public string Disturbed()
        {
            if (Native.GetForegroundWindow() != window) return "anderes Fenster im Vordergrund";
            Point p;
            Native.GetCursorPos(out p);
            return Math.Abs(p.X - expected.X) + Math.Abs(p.Y - expected.Y) > 25 ? "Maus wurde bewegt" : null;
        }
    }

    // Wo die Knöpfe im Schild-Editor liegen (gemessen bei 1920x1080, UI-Skalierung 1.0)
    class EditorLayout
    {
        readonly Rectangle client;
        readonly double scale;

        public EditorLayout(Rectangle client)
        {
            this.client = client;
            scale = client.Height / 1080.0;
        }

        Point Right(int x, int y) { return new Point(client.Right - (int)((1920 - x) * scale), client.Top + (int)(y * scale)); }
        Point Left(int x, int y) { return new Point(client.Left + (int)(x * scale), client.Top + (int)(y * scale)); }

        public Point BrushTool { get { return Right(1655, 197); } }
        // Rand des runden Knopfs, neben dem weißen Symbol: grün, wenn das Werkzeug gewählt ist
        public Point BrushToolEdge { get { return Right(1643, 186); } }
        public Point BrushShape(Brush brush) { return Right(1560 + 48 * (int)brush, 332); }
        public Point SizeField { get { return Right(1867, 383); } }
        public Point SpacingField { get { return Right(1867, 425); } }
        public Point OpacityField { get { return Right(1867, 466); } }
        public Point HexField { get { return Right(1850, 780); } }
        public Point Swatch { get { return Right(1852, 640); } }
        // Überschrift "COLOUR": Klick darauf löst nichts aus, bestätigt aber das Hex-Feld
        public Point Neutral { get { return Right(1700, 531); } }
        public Point Undo { get { return Left(347, 61); } }
        // Bereich zwischen Bildschirmrand und Farbfavoriten, in dem das Schild steht
        public Rectangle Stage { get { var a = Left(8, 105); var b = Right(1380, 1060); return Rectangle.FromLTRB(a.X, a.Y, b.X, b.Y); } }
        public Point StageCenter { get { return new Point((client.Left + Right(1488, 0).X) / 2, client.Top + client.Height / 2); } }
    }
}
