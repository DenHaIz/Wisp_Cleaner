using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Wisp
{
    class Palette
    {
        public bool IsDark;
        public Color Bg, Surface, SurfaceAlt, Hover, Pressed, Border;
        public Color Text, TextDim, Accent, AccentText, Selected, SelectedInactive;
        /// <summary>(As letters each of them is readable on every background of the palette: 4.5 : 1 or more.)</summary>
        public Color Danger, Success, Warning;
        /// <summary>The accent for letters: the accent itself is too dark for them on a dark background.</summary>
        public Color AccentInk;
        /// <summary>The warning's yellow for what is drawn, not written: scales, dots, signs.</summary>
        public Color Amber;
    }

    static class Theme
    {
        /// <summary>Height of buttons, switches and search fields, in design pixels: one row lines up.</summary>
        public const int ControlH = 36;

        public static readonly Palette Dark = new Palette
        {
            IsDark = true,
            Bg = Hex(0x1B1C1F), Surface = Hex(0x232428), SurfaceAlt = Hex(0x2B2D31),
            Hover = Hex(0x33353B), Pressed = Hex(0x3D4048), Border = Hex(0x393B41),
            Text = Hex(0xE6E7EA), TextDim = Hex(0xB2B5BE), Accent = Hex(0x7C4DEB), AccentInk = Hex(0xB79CFF), AccentText = Color.White,
            Selected = Hex(0x3B2E66), SelectedInactive = Hex(0x34373E),
            Danger = Hex(0xFF7B7B), Success = Hex(0x3DD68C), Warning = Hex(0xF5B83D), Amber = Hex(0xF5B83D),
        };

        public static readonly Palette Light = new Palette
        {
            IsDark = false,
            Bg = Hex(0xF3F4F6), Surface = Hex(0xFFFFFF), SurfaceAlt = Hex(0xEDEEF1),
            Hover = Hex(0xE4E6EB), Pressed = Hex(0xD7DAE0), Border = Hex(0xD9DCE2),
            Text = Hex(0x1F2328), TextDim = Hex(0x545C69), Accent = Hex(0x7C3AED), AccentInk = Hex(0x6D28D9), AccentText = Color.White,
            Selected = Hex(0xEDE5FE), SelectedInactive = Hex(0xE6E8EC),
            Danger = Hex(0xC02626), Success = Hex(0x127A39), Warning = Hex(0x9F4A06), Amber = Hex(0xD97706),
        };

        public static Palette Current = Dark;

        /// <summary>Pixels per design pixel: monitor DPI times the window zoom.</summary>
        public static float Scale = 1f;
        /// <summary>Monitor DPI scale (1 = 96 dpi).</summary>
        public static float Dpi = 1f;
        /// <summary>Interface zoom (1 = default window): follows the window's size, or the size picked in the menu.</summary>
        public static float Zoom = 1f;
        public const float MinZoom = 0.85f, MaxZoom = 1.5f;
        public static Font UiFont, UiBold, SmallFont, TitleFont, HeadFont, BigFont;
        /// <summary>The cards at the left of a page: a step larger than what stands beside them.</summary>
        public static Font LeadFont, LeadBold;

        /// <summary>What each font is for, in the order of the fields above: its face and its size at zoom 1 (points).</summary>
        static readonly string[] Faces = { "Segoe UI", "Segoe UI Semibold", "Segoe UI", "Segoe UI Semibold", "Segoe UI Semibold", "Segoe UI Semibold", "Segoe UI", "Segoe UI Semibold" };
        static readonly float[] Points = { 9.5f, 9.5f, 9.5f, 13f, 11f, 24f, 10.5f, 11.5f };
        // Windows draws letters in whole pixels: one font for each height, kept. Between two zoom steps most fonts stay the
        // very same, and with them everything that was measured.
        static readonly System.Collections.Generic.Dictionary<int, Font> fonts = new System.Collections.Generic.Dictionary<int, Font>();
        static readonly System.Collections.Generic.Dictionary<Font, int> roles = new System.Collections.Generic.Dictionary<Font, int>();

        public static void Init(float dpiScale)
        {
            Dpi = dpiScale;
            Zoom = 0;
            SetZoom(1f);
            Current = Settings.Theme == "light" ? Light : Dark;
        }

        /// <summary>Switches sizes and fonts to the given zoom; false when it is already in effect.</summary>
        public static bool SetZoom(float zoom)
        {
            zoom = (float)Math.Round(Math.Max(MinZoom, Math.Min(MaxZoom, zoom)) * 100) / 100;
            if (Math.Abs(zoom - Zoom) < 0.001f) return false;
            Zoom = zoom;
            Scale = Dpi * zoom;
            UiFont = FontOf(0); UiBold = FontOf(1); SmallFont = FontOf(2); TitleFont = FontOf(3); HeadFont = FontOf(4); BigFont = FontOf(5);
            LeadFont = FontOf(6); LeadBold = FontOf(7);
            return true;
        }

        static Font FontOf(int role)
        {
            // (Windows takes the next whole pixel; a quarter less asks for exactly this one.)
            int px = (int)Math.Round(Math.Ceiling(Points[role] * Dpi * 96 / 72 - 0.01) * Zoom), key = px * 16 + role;
            Font f;
            if (!fonts.TryGetValue(key, out f))
            {
                fonts[key] = f = new Font(Faces[role], (px - 0.25f) * 72 / (96 * Dpi));
                roles[f] = role;
            }
            return f;
        }

        /// <summary>The same font role (body, bold, small...) at the current zoom; other fonts are returned as they are.</summary>
        public static Font Remap(Font font)
        {
            int role;
            return roles.TryGetValue(font, out role) ? FontOf(role) : font;
        }

        public static int S(int v)
        {
            return (int)Math.Round(v * Scale);
        }

        /// <summary>Dark is the default; the choice is remembered.</summary>
        public static void Save()
        {
            Settings.Theme = Current.IsDark ? "dark" : "light";
            Settings.Save();
        }

        static Color Hex(int rgb)
        {
            return Color.FromArgb(255, (rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);
        }

        public static GraphicsPath RoundRect(RectangleF r, float radius)
        {
            var path = new GraphicsPath();
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            if (d <= 0.5f)
            {
                path.AddRectangle(r);
                return path;
            }
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static void FillRound(Graphics g, Color color, RectangleF r, float radius)
        {
            using (var path = RoundRect(r, radius))
            using (var b = new SolidBrush(color))
                g.FillPath(b, path);
        }

        /// <summary>
        /// FillRound for large opaque areas (cards, the drop area): the body as plain rectangles and only the
        /// four corners anti-aliased. Same picture, but an anti-aliased fill of a whole card cost ~8 ms a paint
        /// at 150 %; this is well under one.
        /// </summary>
        public static void FillRoundFast(Graphics g, Color color, RectangleF r, float radius)
        {
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            if (color.A < 255 || d <= 1 || r.Width * r.Height < 20000)
            {
                FillRound(g, color, r, radius);
                return;
            }
            var mode = g.SmoothingMode;
            float k = d / 2;
            using (var b = new SolidBrush(color))
            {
                // Overlapping by a pixel: the same opaque colour, so no seams where the parts meet.
                g.SmoothingMode = SmoothingMode.None;
                g.FillRectangle(b, r.X + k - 1, r.Y, r.Width - d + 2, r.Height);
                g.FillRectangle(b, r.X, r.Y + k - 1, r.Width, r.Height - d + 2);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.FillPie(b, r.X, r.Y, d, d, 180, 90);
                g.FillPie(b, r.Right - d, r.Y, d, d, 270, 90);
                g.FillPie(b, r.Right - d, r.Bottom - d, d, d, 0, 90);
                g.FillPie(b, r.X, r.Bottom - d, d, d, 90, 90);
            }
            g.SmoothingMode = mode;
        }

        /// <summary>
        /// A chart's line with its filling down to "bottom". The filling is drawn without smoothing: the smooth line covers
        /// its upper edge, and smoothing an area this large took longer than all the rest of the chart.
        /// </summary>
        public static void DrawTrend(Graphics g, Pen line, Brush fill, List<PointF> pts, float bottom)
        {
            if (pts.Count < 2) return;
            var area = new PointF[pts.Count + 2];
            pts.CopyTo(area);
            area[pts.Count] = new PointF(pts[pts.Count - 1].X, bottom);
            area[pts.Count + 1] = new PointF(pts[0].X, bottom);
            var mode = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.None;
            g.FillPolygon(fill, area);
            g.SmoothingMode = mode;
            g.DrawLines(line, pts.ToArray());
        }

        public static void DrawRound(Graphics g, Color color, RectangleF r, float radius)
        {
            using (var path = RoundRect(r, radius))
            using (var pen = new Pen(color))
                g.DrawPath(pen, path);
        }

        /// <summary>Round corners for a small window of its own (Windows 11; older ones leave it as it is).</summary>
        public static void RoundCorners(IntPtr hwnd)
        {
            int round = 2;   // DWMWCP_ROUND
            try { DwmSetWindowAttribute(hwnd, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref round, 4); }
            catch { }
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        [DllImport("user32.dll")]
        static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

        /// <summary>Dark or light window title bar (Windows 10 20H1+ / 11).</summary>
        public static void ApplyTitleBar(IntPtr hwnd)
        {
            int on = Current.IsDark ? 1 : 0;
            try
            {
                if (DwmSetWindowAttribute(hwnd, 20, ref on, 4) != 0)
                    DwmSetWindowAttribute(hwnd, 19, ref on, 4);
                // SWP_NOSIZE | SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED
                SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0004 | 0x0010 | 0x0020);
            }
            catch { }
        }
    }
}
