using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Wisp
{
    /// <summary>
    /// All drawn text goes through here: GDI (TextRenderer) with the system's ClearType, crisp like the
    /// rest of Windows. Positions are rounded to whole pixels, where GDI draws text sharp. One place,
    /// so drawing and measuring always agree and the renderer can be changed for the whole app.
    /// </summary>
    static class TextDraw
    {
        /// <summary>Tests: told of every text that does not fit its place.</summary>
        internal static Action<string> Cut;
        /// <summary>Tests: told of every text before it is drawn (is it readable on what lies under it?).</summary>
        internal static Action<Graphics, string, Rectangle, Color, TextFormatFlags> Drawn;

        /// <summary>Set while a control is asked what it draws at a point: nothing is drawn then (<see cref="FullText"/>).</summary>
        [ThreadStatic] internal static TextLook Looking;

        /// <summary>Text keeps to the clip of its Graphics while this is set: rows that unfold. (GDI ignores the clip otherwise; keeping to it takes longer.)</summary>
        [ThreadStatic] internal static bool Clipped;

        /// <summary>Is there more of the text than its place shows?</summary>
        public static bool IsCut(string text, Font font, Rectangle r, TextFormatFlags f)
        {
            bool wrap = (f & TextFormatFlags.WordBreak) != 0;
            var need = MeasureText(text, font, wrap ? new Size(r.Width, 0) : Size.Empty, f & ~(TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter | TextFormatFlags.Bottom));
            return wrap ? need.Height > r.Height + 3 : need.Width > r.Width + 1;
        }

        public static void DrawText(Graphics g, string text, Font font, Rectangle r, Color color, TextFormatFlags f)
        {
            if (string.IsNullOrEmpty(text) || r.Width <= 0 || r.Height <= 0) return;
            if (Looking != null) { Looking.See(text, font, r, f); return; }
            if (Cut != null && IsCut(text, font, r, f)) Cut(text);
            if (Drawn != null) Drawn(g, text, r, color, f);
            if ((f & Middle) == Middle) r.Y -= Lift(font, r.Height);
            TextRenderer.DrawText(g, text, font, r, color, Clipped ? f | TextFormatFlags.PreserveGraphicsClipping : f);
        }

        const TextFormatFlags Middle = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine;

        /// <summary>
        /// Windows centres the whole line, with the room for tails under it: the larger the letters, the lower they stand
        /// (two pixels at 150 %). Here the capital letters are in the middle; this is how much higher they go for it.
        /// </summary>
        public static int Lift(Font font, int height)
        {
            var l = LineOf(font);
            return (height - l.Height) / 2 - LineTop(font, height);
        }

        /// <summary>Where a line begins whose capital letters are to stand in the middle of a height.</summary>
        public static int LineTop(Font font, int height)
        {
            var l = LineOf(font);
            return (int)Math.Floor((height - l.Capital) / 2.0) - (l.Ascent - l.Capital);
        }

        /// <summary>How far down a height its letters stand (see <see cref="LineTop"/>).</summary>
        public static int Baseline(Font font, int height) { return LineTop(font, height) + LineOf(font).Ascent; }

        static Line LineOf(Font font)
        {
            if (lines == null) lines = new Dictionary<Font, Line>(new Same());
            Line l;
            if (lines.TryGetValue(font, out l)) return l;
            if (screen == null) screen = new ScreenDc();
            l = screen.Measure(font);
            if (lines.Count > 400) lines.Clear();
            lines[font] = l;
            return l;
        }

        [ThreadStatic] static Dictionary<Font, Line> lines;

        struct Line { public int Height, Ascent, Capital; }

        sealed class Same : IEqualityComparer<Font>
        {
            public bool Equals(Font a, Font b) { return ReferenceEquals(a, b); }
            public int GetHashCode(Font f) { return RuntimeHelpers.GetHashCode(f); }
        }

        /// <summary>The background is already painted under the text everywhere here.</summary>
        public static void DrawText(Graphics g, string text, Font font, Rectangle r, Color color, Color back, TextFormatFlags f)
        {
            DrawText(g, text, font, r, color, f);
        }

        /// <summary>For rows that move: snapped to the nearest pixel (not cut down), so text sits where its row is.</summary>
        public static void DrawText(Graphics g, string text, Font font, RectangleF r, Color color, TextFormatFlags f)
        {
            DrawText(g, text, font, Rectangle.Round(r), color, f);
        }

        public static Size MeasureText(string text, Font font, Size proposed, TextFormatFlags f)
        {
            // (The overload without a device ignores NoPadding: every text came out 8 to 12 pixels too wide, and whatever
            // was centred by that stood to the left of the middle.)
            if (string.IsNullOrEmpty(text) || font == null) return Size.Empty;
            // The same words are asked for again and again while a window is resized: most of the time went here.
            if ((f & TextFormatFlags.WordBreak) == 0) return Known(text, font, proposed.Width, proposed.Height, f);
            // (Words that fit without being wrapped are as large in any wider place.)
            if (proposed.Width <= 0) return Known(text, font, proposed.Width, proposed.Height, f);
            var free = Known(text, font, 100000, 0, f);
            return free.Width <= proposed.Width ? free : Known(text, font, proposed.Width, proposed.Height, f);
        }

        static Size Known(string text, Font font, int width, int height, TextFormatFlags f)
        {
            if (known == null) known = new Dictionary<Asked, Size>();
            var key = new Asked { Text = text, Font = font, Width = width, Height = height, Flags = f };
            Size size;
            if (known.TryGetValue(key, out size)) return size;
            if (screen == null) screen = new ScreenDc();
            size = TextRenderer.MeasureText(screen, text, font, new Size(width, height), f);
            if (known.Count > 8000) known.Clear();
            known[key] = size;
            return size;
        }

        [ThreadStatic] static Dictionary<Asked, Size> known;

        struct Asked : IEquatable<Asked>
        {
            public string Text;
            public Font Font;
            public int Width, Height;
            public TextFormatFlags Flags;

            public bool Equals(Asked o) { return Width == o.Width && Height == o.Height && Flags == o.Flags && ReferenceEquals(Font, o.Font) && Text == o.Text; }
            public override bool Equals(object o) { return o is Asked && Equals((Asked)o); }
            public override int GetHashCode() { unchecked { return ((Text.GetHashCode() * 31 + RuntimeHelpers.GetHashCode(Font)) * 31 + Width) * 31 + Height * 7 + (int)Flags; } }
        }

        [ThreadStatic] static ScreenDc screen;

        /// <summary>A device to measure on, one for each thread.</summary>
        sealed class ScreenDc : IDeviceContext
        {
            [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
            [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
            [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
            [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
            [DllImport("gdi32.dll", EntryPoint = "GetTextMetricsW")] static extern bool GetTextMetrics(IntPtr dc, [Out] int[] metrics);
            [DllImport("gdi32.dll", EntryPoint = "GetGlyphOutlineW")] static extern uint GetGlyphOutline(IntPtr dc, uint letter, uint format, [Out] int[] metrics, uint size, IntPtr data, int[] turn);

            /// <summary>The height of a line, how far down the letters stand, how tall a capital is.</summary>
            public Line Measure(Font font)
            {
                IntPtr hf = font.ToHfont(), old = SelectObject(dc, hf);
                // TEXTMETRICW: height, ascent, descent… (60 bytes); GLYPHMETRICS: width, height, x, y of the top…; MAT2: 1 0 0 1.
                int[] m = new int[16], glyph = new int[6];
                bool ok = GetTextMetrics(dc, m) && GetGlyphOutline(dc, 'H', 0, glyph, 0, IntPtr.Zero, new[] { 1 << 16, 0, 0, 1 << 16 }) != uint.MaxValue;
                SelectObject(dc, old);
                DeleteObject(hf);
                // (No outline: as Windows does it.)
                return ok ? new Line { Height = m[0], Ascent = m[1], Capital = glyph[3] } : new Line { Height = font.Height, Ascent = font.Height, Capital = font.Height };
            }

            IntPtr dc = CreateCompatibleDC(IntPtr.Zero);

            public IntPtr GetHdc() { return dc; }
            public void ReleaseHdc() { }
            public void Dispose() { if (dc != IntPtr.Zero) DeleteDC(dc); dc = IntPtr.Zero; GC.SuppressFinalize(this); }
            ~ScreenDc() { Dispose(); }
        }
    }

    /// <summary>A plain label drawn with <see cref="TextDraw"/> (headings, dialog text).</summary>
    class SmoothLabel : Label
    {
        public SmoothLabel()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            UseMnemonic = false;
        }

        /// <summary>A docked text of several lines is always as tall as it takes at the width it has.</summary>
        public void FitHeight()
        {
            Wrap = true;
            Action fit = () =>
            {
                if (Width < 50) return;
                int h = TextDraw.MeasureText(Text, Font, new Size(Width, 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + Theme.S(14);
                if (Height != h) Height = h;
            };
            SizeChanged += (s, e) => fit();
            TextChanged += (s, e) => fit();
            fit();
        }

        /// <summary>Goes on to the next line where it does not fit (without AutoSize too: a label docked at the top).</summary>
        public bool Wrap;

        TextFormatFlags Flags
        {
            get
            {
                var f = TextFormatFlags.NoPrefix | (Wrap || AutoSize && MaximumSize.Width > 0 ? TextFormatFlags.WordBreak : TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
                switch (TextAlign)
                {
                    case ContentAlignment.MiddleLeft: f |= TextFormatFlags.VerticalCenter; break;
                    case ContentAlignment.MiddleCenter: f |= TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter; break;
                    case ContentAlignment.MiddleRight: f |= TextFormatFlags.VerticalCenter | TextFormatFlags.Right; break;
                    case ContentAlignment.TopCenter: f |= TextFormatFlags.HorizontalCenter; break;
                    case ContentAlignment.TopRight: f |= TextFormatFlags.Right; break;
                }
                return f;
            }
        }

        public override Size GetPreferredSize(Size proposed)
        {
            int max = MaximumSize.Width > 0 ? MaximumSize.Width : proposed.Width;
            Size s = TextDraw.MeasureText(Text, Font, new Size(Math.Max(0, max - Padding.Horizontal), 0), Flags);
            s = new Size(s.Width + Padding.Horizontal, Math.Max(s.Height, Font.Height) + Padding.Vertical);
            if (MaximumSize.Width > 0) s.Width = Math.Min(s.Width, MaximumSize.Width);
            return s;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var r = new Rectangle(Padding.Left, Padding.Top, Width - Padding.Horizontal, Height - Padding.Vertical);
            TextDraw.DrawText(e.Graphics, Text, Font, r, Enabled ? ForeColor : Theme.Current.TextDim, Flags);
        }
    }
}
