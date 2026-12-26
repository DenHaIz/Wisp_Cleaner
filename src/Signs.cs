using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace Wisp
{
    /// <summary>
    /// Every sign in the program ("@name"), drawn as lines: one thickness, round ends, no filled shapes, all of the same
    /// size. A font's signs differ in all of that and are drawn as text, pixel by pixel.
    /// </summary>
    static class Signs
    {
        /// <summary>The sizes in use (design pixels): beside a line of text, in small print, in a tile, on a large card, in an empty list.</summary>
        public const int InText = 16, Small = 13, InTile = 20, Lead = 28, Empty = 36;

        class Shape { public GraphicsPath Lines = new GraphicsPath(), Dots = new GraphicsPath(); }
        static readonly Dictionary<string, Shape> made = new Dictionary<string, Shape>();

        /// <summary>The field the signs are drawn on: from -10 to 10.</summary>
        const float Field = 20;

        /// <summary>Draws the sign into a square of that size (pixels) round c.</summary>
        public static void Draw(Graphics g, string name, PointF c, float size, Color color)
        {
            if (string.IsNullOrEmpty(name)) return;
            Shape s;
            if (!made.TryGetValue(name, out s)) made[name] = s = Make(name);
            // Larger signs have thicker lines, but not in proportion: beside each other all look equally bold.
            float scale = Theme.Scale, line = Math.Max(1.25f, scale * 0.95f + size * 0.036f), k = size / Field;
            var state = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TranslateTransform(c.X, c.Y);
            g.ScaleTransform(k, k);
            using (var pen = new Pen(color, line / k) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawPath(pen, s.Lines);
                if (s.Dots.PointCount > 0)
                    using (var b = new SolidBrush(color)) g.FillPath(b, s.Dots);
            }
            g.Restore(state);
        }

        /// <summary>What is written on a button: the sign and the word, together in the middle of it.</summary>
        public static void Caption(Graphics g, RectangleF r, string name, string text, Font font, Color word, Color sign)
        {
            const TextFormatFlags One = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
            int size = Theme.S(InText), gap = Theme.S(8), w = TextDraw.MeasureText(text, font, Size.Empty, One & ~TextFormatFlags.EndEllipsis).Width;
            float x = r.X + Math.Max(Theme.S(8), (float)Math.Round((r.Width - size - gap - w) / 2));
            Draw(g, name, new PointF(x + size / 2f, r.Y + r.Height / 2), size, sign);
            x += size + gap;
            TextDraw.DrawText(g, text, font, new RectangleF(x, r.Y, Math.Min(w + 1, r.Right - x - Theme.S(4)), r.Height), word, One);
        }

        public static void Draw(Graphics g, string name, RectangleF r, float size, Color color)
        {
            Draw(g, name, new PointF(r.X + r.Width / 2, r.Y + r.Height / 2), size, color);
        }

        /// <summary>The tile under a sign: quiet enough for thin lines to stand out on it. on: 0..1, picked.</summary>
        public static Color Tile(Color back, Color tone, float on)
        {
            return Anim.Blend(back, tone, Theme.Current.IsDark ? 0.07f + 0.07f * on : 0.05f + 0.05f * on);
        }

        /// <summary>Tests: whether there is a drawing of that name.</summary>
        public static bool Has(string name) { return Make(name).Lines.PointCount > 0; }

        // ---------- the tools ----------

        static void Box(GraphicsPath to, float x, float y, float w, float h, float radius)
        {
            using (var r = Theme.RoundRect(new RectangleF(x, y, w, h), radius)) { to.StartFigure(); to.AddPath(r, false); }
        }

        static void Line(GraphicsPath to, params float[] xy)
        {
            to.StartFigure();
            to.AddLines(Points(xy));
        }

        static PointF[] Points(float[] xy) { return Enumerable.Range(0, xy.Length / 2).Select(i => new PointF(xy[i * 2], xy[i * 2 + 1])).ToArray(); }

        static void Circle(GraphicsPath to, float cx, float cy, float r) { to.StartFigure(); to.AddEllipse(cx - r, cy - r, r * 2, r * 2); }

        /// <summary>A part of a circle, joined to what was drawn before unless a new figure was started.</summary>
        static void Turn(GraphicsPath to, float cx, float cy, float r, float from, float sweep) { to.AddArc(cx - r, cy - r, r * 2, r * 2, from, sweep); }

        static void Arc(GraphicsPath to, float cx, float cy, float r, float from, float sweep) { to.StartFigure(); Turn(to, cx, cy, r, from, sweep); }

        /// <summary>A line through the points with its corners rounded.</summary>
        static void Bent(GraphicsPath to, float radius, bool closed, params float[] xy)
        {
            var p = Points(xy);
            int n = p.Length;
            to.StartFigure();
            var at = closed ? Toward(p[0], p[1], radius) : p[0];
            for (int i = 1; i <= n; i++)
            {
                if (!closed && i >= n - 1) { to.AddLine(at, p[n - 1]); break; }
                PointF corner = p[i % n], a = Toward(corner, p[(i - 1) % n], radius), b = Toward(corner, p[(i + 1) % n], radius);
                to.AddLine(at, a);
                // (A quadratic curve round the corner, written as a cubic one.)
                to.AddBezier(a, Part(a, corner), Part(b, corner), b);
                at = b;
            }
            if (closed) to.CloseFigure();
        }

        static PointF Part(PointF a, PointF b) { return new PointF(a.X + (b.X - a.X) * 2 / 3, a.Y + (b.Y - a.Y) * 2 / 3); }

        static PointF Toward(PointF from, PointF to, float by)
        {
            float dx = to.X - from.X, dy = to.Y - from.Y, d = (float)Math.Sqrt(dx * dx + dy * dy);
            float k = Math.Min(by, d / 2) / d;
            return new PointF(from.X + dx * k, from.Y + dy * k);
        }

        static void Gear(GraphicsPath to)
        {
            const int Teeth = 8;
            var xy = new List<float>();
            for (int i = 0; i < Teeth; i++)
                foreach (var t in new[] { new[] { -15f, 6.9f }, new[] { -9f, 9.8f }, new[] { 9f, 9.8f }, new[] { 15f, 6.9f } })
                {
                    double a = (i * 360.0 / Teeth + t[0] - 90) * Math.PI / 180;
                    xy.Add((float)(Math.Cos(a) * t[1]));
                    xy.Add((float)(Math.Sin(a) * t[1]));
                }
            Bent(to, 1.1f, true, xy.ToArray());
        }

        // ---------- the drawings ----------

        static Shape Make(string name)
        {
            var o = new Shape();
            GraphicsPath l = o.Lines, d = o.Dots;
            switch (name)
            {
                // arrows and marks
                case "@down": Line(l, -6.5f, -3, 0, 3.5f, 6.5f, -3); break;
                case "@up": Line(l, -6.5f, 3, 0, -3.5f, 6.5f, 3); break;
                case "@back": Line(l, 8.5f, 0, -8.5f, 0); Line(l, -2.5f, -6, -8.5f, 0, -2.5f, 6); break;
                case "@close": Line(l, -7, -7, 7, 7); Line(l, 7, -7, -7, 7); break;
                case "@check": Line(l, -8.5f, 0.5f, -3, 6, 8.5f, -5.8f); break;
                case "@done": Circle(l, 0, 0, 9.3f); Line(l, -4.2f, 0.3f, -1.2f, 3.3f, 4.4f, -3); break;
                case "@info": Circle(l, 0, 0, 9.3f); Line(l, 0, -0.5f, 0, 4.6f); Circle(d, 0, -4.4f, 1.25f); break;
                case "@error": Circle(l, 0, 0, 9.3f); Line(l, 0, -4.8f, 0, 0.6f); Circle(d, 0, 4.4f, 1.25f); break;
                case "@other": Circle(l, 0, 0, 9.3f); Arc(l, 0, -2.4f, 2.7f, 190, 215); l.AddLine(1.6f, -0.2f, 0, 1.5f); Circle(d, 0, 5, 1.25f); break;
                case "@warning": Bent(l, 2.6f, true, 0, -10.4f, 10.8f, 8.8f, -10.8f, 8.8f); Line(l, 0, -3.2f, 0, 2); Circle(d, 0, 5.3f, 1.25f); break;
                case "@download": Line(l, 0, -9.3f, 0, 3.8f); Line(l, -5.5f, -1.7f, 0, 3.8f, 5.5f, -1.7f); Line(l, -8, 9, 8, 9); break;
                case "@upload": Line(l, 0, 4, 0, -9.3f); Line(l, -5.5f, -3.8f, 0, -9.3f, 5.5f, -3.8f); Line(l, -8, 9, 8, 9); break;
                case "@refresh": Arc(l, 0, 0.5f, 8.8f, -30, -300); Line(l, 8.6f, -8.8f, 7.8f, -3.7f, 2.7f, -4.6f); break;
                case "@history": Arc(l, 0, 0.5f, 8.8f, 210, 300); Line(l, -8.6f, -8.8f, -7.8f, -3.7f, -2.7f, -4.6f); Line(l, 0, -4, 0, 1, 3.4f, 3); break;
                case "@sync":
                    Arc(l, 0, 0, 8.8f, 192, 138); Line(l, 8.2f, -9.4f, 7.8f, -4.3f, 2.7f, -4.6f);
                    Arc(l, 0, 0, 8.8f, 12, 138); Line(l, -8.2f, 9.4f, -7.8f, 4.3f, -2.7f, 4.6f);
                    break;
                case "@undo": Line(l, -4.5f, -9, -9, -4.5f, -4.5f, 0); Line(l, -9, -4.5f, 2.8f, -4.5f); Turn(l, 2.8f, 1.6f, 6.1f, -90, 180); l.AddLine(2.8f, 7.7f, -3.5f, 7.7f); break;
                case "@open": Bent(l, 2.4f, false, -1, -7.5f, -9, -7.5f, -9, 9, 7.5f, 9, 7.5f, 1); Line(l, -0.5f, 0.5f, 9.3f, -9.3f); Line(l, 3, -9.3f, 9.3f, -9.3f, 9.3f, -3); break;
                case "@play": Bent(l, 2.2f, true, -6, -9.4f, 9, 0, -6, 9.4f); break;
                case "@pause": Box(l, -7.5f, -8.5f, 5, 17, 1.6f); Box(l, 2.5f, -8.5f, 5, 17, 1.6f); break;
                case "@stop": Box(l, -7.8f, -7.8f, 15.6f, 15.6f, 2.6f); break;
                case "@search": Circle(l, -1.8f, -1.8f, 7.2f); Line(l, 3.5f, 3.5f, 9.3f, 9.3f); break;
                case "@menu": foreach (int y in new[] { -6, 0, 6 }) Line(l, -9, y, 9, y); break;
                case "@list": foreach (int y in new[] { -6, 0, 6 }) { Circle(d, -8, y, 1.35f); Line(l, -3.5f, y, 9, y); } break;
                case "@sliders":   // three measures, each set differently
                    foreach (var s in new[] { new[] { -6.5f, 3.5f }, new[] { 0, -3.5f }, new[] { 6.5f, 4.5f } })
                    {
                        Circle(l, s[1], s[0], 2.3f);
                        Line(l, -9.3f, s[0], s[1] - 2.3f, s[0]);
                        Line(l, s[1] + 2.3f, s[0], 9.3f, s[0]);
                    }
                    break;

                // things people do with
                case "@copy": Box(l, -4, -4, 13.3f, 13.3f, 2.6f); Bent(l, 2.6f, false, -7, 4.3f, -9.3f, 4.3f, -9.3f, -9.3f, 4.3f, -9.3f, 4.3f, -7); break;
                case "@file": Bent(l, 2.2f, true, -7.5f, -9.6f, 2.5f, -9.6f, 7.5f, -4.6f, 7.5f, 9.6f, -7.5f, 9.6f); Line(l, 2, -9, 2, -4.2f, 7, -4.2f); break;
                case "@report": Bent(l, 2.2f, true, -7.5f, -9.6f, 2.5f, -9.6f, 7.5f, -4.6f, 7.5f, 9.6f, -7.5f, 9.6f); Line(l, -3.6f, 5.5f, -3.6f, 2.5f); Line(l, 0, 5.5f, 0, -1.5f); Line(l, 3.6f, 5.5f, 3.6f, 1); break;
                case "@folder": Bent(l, 2.2f, true, -9.6f, -8, -2.8f, -8, -0.2f, -4.8f, 9.6f, -4.8f, 9.6f, 8, -9.6f, 8); break;
                case "@save": Bent(l, 2.2f, true, -9, -9, 5, -9, 9, -5, 9, 9, -9, 9); Line(l, -4.8f, 9, -4.8f, 2.4f, 4.8f, 2.4f, 4.8f, 9); Line(l, -4.8f, -9, -4.8f, -4.6f, 2.6f, -4.6f); break;
                case "@trash": Line(l, -9, -6, 9, -6); Bent(l, 1.6f, false, -3.6f, -6, -3.6f, -9.6f, 3.6f, -9.6f, 3.6f, -6); Bent(l, 2.2f, false, -7, -6, -6, 9.6f, 6, 9.6f, 7, -6); Line(l, -2.3f, -1.6f, -2.3f, 5.2f); Line(l, 2.3f, -1.6f, 2.3f, 5.2f); break;
                case "@broom":
                    Line(l, 9.6f, -9.6f, 2.6f, -2.6f);
                    Bent(l, 1.6f, true, -0.6f, -4.6f, 4.6f, 0.6f, -1.4f, 9.4f, -9.4f, 1.4f);
                    Line(l, -2.8f, -2.9f, 2.9f, 2.8f); Line(l, -4.6f, 3.4f, -2.2f, 0.8f); Line(l, -1.6f, 6.2f, 0.6f, 3.6f);
                    break;
                case "@edit": Bent(l, 1.4f, true, -9.4f, 9.4f, -8.2f, 4, 4.6f, -8.8f, 8.8f, -4.6f, -4, 8.2f); Line(l, 1.8f, -6, 6, -1.8f); break;
                case "@settings": Gear(l); Circle(l, 0, 0, 2.9f); break;
                case "@wrench":
                    l.StartFigure();
                    l.AddLine(10.1f, -6, 6.7f, -2.6f); l.AddLine(6.7f, -2.6f, 2.6f, -6.7f); l.AddLine(2.6f, -6.7f, 6, -10.1f);
                    Turn(l, 4.3f, -4.3f, 6, -73, -127);
                    Turn(l, -6.6f, 6.6f, 2.7f, 225, -180);
                    Turn(l, 4.3f, -4.3f, 6, 110, -127);
                    l.CloseFigure();
                    break;
                case "@id":   // a card with a face on it
                    Box(l, -9.8f, -7.5f, 19.6f, 15, 2.8f); Circle(l, -4.4f, -1.9f, 1.9f); Arc(l, -4.4f, 5.4f, 3.2f, 200, 140); Line(l, 2.2f, -2, 6, -2); Line(l, 2.2f, 2.3f, 6, 2.3f); break;
                case "@lock": Box(l, -7.6f, -1.6f, 15.2f, 11.2f, 2.6f); Line(l, -4.5f, -1.6f, -4.5f, -5); Turn(l, 0, -5, 4.5f, 180, 180); l.AddLine(4.5f, -5, 4.5f, -1.6f); Line(l, 0, 2.8f, 0, 5.2f); break;
                case "@shield":
                    l.StartFigure();
                    l.AddLine(0, -9.8f, 8.2f, -6.8f); l.AddLine(8.2f, -6.8f, 8.2f, -0.5f); l.AddBezier(8.2f, -0.5f, 8.2f, 5, 4.5f, 8, 0, 9.8f);
                    l.AddBezier(0, 9.8f, -4.5f, 8, -8.2f, 5, -8.2f, -0.5f); l.AddLine(-8.2f, -0.5f, -8.2f, -6.8f); l.CloseFigure();
                    Line(l, -3.6f, 0, -0.9f, 2.7f, 3.8f, -2.4f);
                    break;
                case "@finger": foreach (var r in new[] { new[] { 9.2f, 3.5f }, new[] { 5.5f, 7.5f }, new[] { 1.9f, 9 } }) { Line(l, -r[0], r[1], -r[0], -0.4f); Turn(l, 0, -0.4f, r[0], 180, 180); l.AddLine(r[0], -0.4f, r[0], r[1]); } break;
                case "@text": Line(l, -9.8f, 7.5f, -4, -8, 1.8f, 7.5f); Line(l, -7.7f, 2.2f, -0.3f, 2.2f); Line(l, 3.6f, 7.5f, 6.7f, -1, 9.8f, 7.5f); break;
                case "@megaphone": Bent(l, 1.8f, true, -9.3f, -3.4f, 9.3f, -8.8f, 9.3f, 6.6f, -9.3f, 2.4f); Bent(l, 1.8f, false, -5.6f, 3.6f, -4.6f, 9, 0.6f, 9, 0.6f, 5); break;
                case "@work": Box(l, -9.8f, -5.6f, 19.6f, 14.6f, 2.8f); Bent(l, 2, false, -4, -5.6f, -4, -9.4f, 4, -9.4f, 4, -5.6f); Line(l, -9.8f, 1, 9.8f, 1); Line(l, 0, -0.8f, 0, 2.8f); break;

                // time, power
                case "@clock": Circle(l, 0, 0, 9.3f); Line(l, 0, -5, 0, 0.3f, 3.8f, 2.4f); break;
                case "@timer": Circle(l, 0, 1.6f, 7.9f); Line(l, -2.8f, -9.6f, 2.8f, -9.6f); Line(l, 0, -9.6f, 0, -6.3f); Line(l, 0, 1.6f, 2.9f, -1.3f); break;
                case "@power": Arc(l, 0, 0.9f, 8.6f, -52, 284); Line(l, 0, -9.3f, 0, 0); break;
                case "@bolt": Bent(l, 1.2f, true, 2, -10, -7, 1.8f, -0.8f, 1.8f, -2, 10, 7, -1.8f, 0.8f, -1.8f); break;
                case "@leaf":
                    l.StartFigure();
                    l.AddBezier(-5.6f, 6, -10.5f, -4.5f, -2, -9.6f, 9.2f, -9.2f);
                    l.AddBezier(9.2f, -9.2f, 9.8f, 3.5f, 2, 10, -5.6f, 6);
                    l.CloseFigure();
                    Line(l, -9.4f, 9.6f, -5.6f, 6, 2.2f, -1.8f);
                    break;
                case "@moon": Arc(l, 0, 0, 9.3f, 8, 254); Turn(l, 4.4f, -4.4f, 7.4f, 221, -172); l.CloseFigure(); break;
                case "@sun": Circle(l, 0, 0, 4.2f); for (int i = 0; i < 8; i++) { double a = i * Math.PI / 4; float x = (float)Math.Cos(a), y = (float)Math.Sin(a); Line(l, x * 7.6f, y * 7.6f, x * 9.4f, y * 9.4f); } break;
                case "@gauge": Arc(l, 0, 1.8f, 9.3f, 155, 230); Line(l, 0, 1.8f, 4.4f, -3.6f); Circle(d, 0, 1.8f, 1.9f); break;
                case "@low": Line(l, -9.3f, -6.5f, -3.2f, -0.4f, 0.8f, -4.4f, 9, 5.8f); Line(l, 9, -0.6f, 9, 5.8f, 2.6f, 5.8f); break;
                case "@battery": Box(l, -9.8f, -5.6f, 17, 11.2f, 2.6f); Line(l, 9.9f, -1.8f, 9.9f, 1.8f); Line(l, -5.8f, -1.6f, -5.8f, 1.6f); Line(l, -1.9f, -1.6f, -1.9f, 1.6f); break;

                // windows and programs
                case "@window": Box(l, -9.8f, -8.4f, 19.6f, 16.8f, 2.6f); Line(l, -9.8f, -3.4f, 9.8f, -3.4f); break;
                case "@layout": Box(l, -9.6f, -8.8f, 19.2f, 17.6f, 2.6f); Line(l, -3.2f, -8.8f, -3.2f, 8.8f); Line(l, -3.2f, -2, 9.6f, -2); break;
                case "@windows": foreach (float x in new[] { -9.2f, 1.2f }) foreach (float y in new[] { -9.2f, 1.2f }) Box(l, x, y, 8, 8, 0.8f); break;
                case "@apps": Box(l, -9.4f, -9.4f, 7.6f, 7.6f, 1.8f); Box(l, -9.4f, 1.8f, 7.6f, 7.6f, 1.8f); Box(l, 1.8f, 1.8f, 7.6f, 7.6f, 1.8f); Circle(l, 5.6f, -5.6f, 3.9f); break;
                case "@layers": Bent(l, 1.2f, true, 0, -9.6f, 9.8f, -4.3f, 0, 1, -9.8f, -4.3f); Line(l, -9.3f, 0.4f, 0, 5.4f, 9.3f, 0.4f); Line(l, -9.3f, 4.8f, 0, 9.8f, 9.3f, 4.8f); break;
                case "@widgets": Box(l, -9.3f, -9.3f, 7.6f, 11, 1.8f); Box(l, -9.3f, 5.1f, 7.6f, 4.2f, 1.5f); Box(l, 1.7f, -9.3f, 7.6f, 4.2f, 1.5f); Box(l, 1.7f, -1.7f, 7.6f, 11, 1.8f); break;
                case "@start": Circle(l, 0, 0, 9.3f); Bent(l, 1.2f, true, -3, -4.6f, 5, 0, -3, 4.6f); break;
                case "@motion": Box(l, -2.6f, -8.8f, 12, 17.6f, 2.6f); Line(l, -6.3f, -6, -6.3f, 6); Line(l, -9.6f, -3.2f, -9.6f, 3.2f); break;
                case "@drop":
                    l.StartFigure();
                    l.AddBezier(0, -9.8f, 3.4f, -5.6f, 7.2f, -1.6f, 7.2f, 2.6f); Turn(l, 0, 2.6f, 7.2f, 0, 180); l.AddBezier(-7.2f, 2.6f, -7.2f, -1.6f, -3.4f, -5.6f, 0, -9.8f); l.CloseFigure();
                    Arc(l, 0, 2.6f, 3.4f, 5, 80);
                    break;
                case "@packet": Bent(l, 1.2f, true, 0, -9.9f, 8.8f, -5, 8.8f, 5, 0, 9.9f, -8.8f, 5, -8.8f, -5); Line(l, -8.3f, -4.7f, 0, 0, 8.3f, -4.7f); Line(l, 0, 0, 0, 9.4f); break;
                case "@server": foreach (float y in new[] { -9.2f, 1.6f }) { Box(l, -9.4f, y, 18.8f, 7.6f, 2); Circle(d, -5.4f, y + 3.8f, 1.25f); Line(l, 1.5f, y + 3.8f, 5.6f, y + 3.8f); } break;

                // the network
                case "@globe": Circle(l, 0, 0, 9.3f); l.StartFigure(); l.AddEllipse(-4.1f, -9.3f, 8.2f, 18.6f); Line(l, -9.3f, 0, 9.3f, 0); break;
                case "@wifi":   // (two waves: a third one was too short to read as an arc and lay on the dot)
                    foreach (float r in new[] { 12.8f, 7.2f }) Arc(l, 0, 6.2f, r, 223, 94);
                    Circle(d, 0, 6.2f, 2);
                    break;
                case "@cable":   // the socket
                    Box(l, -9.4f, -9.4f, 18.8f, 18.8f, 2.8f);
                    Bent(l, 0.8f, true, -5.2f, 4.6f, -5.2f, -1.6f, -2.6f, -1.6f, -2.6f, -4.8f, 2.6f, -4.8f, 2.6f, -1.6f, 5.2f, -1.6f, 5.2f, 4.6f);
                    break;
                case "@network": Box(l, -3.6f, -9.4f, 7.2f, 6, 1.6f); Box(l, -9.6f, 3.4f, 7.2f, 6, 1.6f); Box(l, 2.4f, 3.4f, 7.2f, 6, 1.6f); Line(l, 0, -3.4f, 0, 0); Line(l, -6, 3.4f, -6, 0, 6, 0, 6, 3.4f); break;
                case "@mobile": foreach (var b in new[] { new[] { -8.4f, 4.5f }, new[] { -2.8f, 0.2f }, new[] { 2.8f, -4.2f }, new[] { 8.4f, -8.6f } }) Line(l, b[0], 8.6f, b[0], b[1]); break;
                case "@antenna":
                    foreach (float r in new[] { 4.9f, 9.3f }) { Arc(l, 0, -1.8f, r, -42, 84); Arc(l, 0, -1.8f, r, 138, 84); }
                    Circle(d, 0, -1.8f, 1.7f); Line(l, 0, 1.4f, 0, 9.3f);
                    break;
                case "@pulse": Line(l, -9.8f, 0.6f, -5.6f, 0.6f, -2.6f, -7.6f, 2.4f, 7.8f, 5.2f, 0.6f, 9.8f, 0.6f); break;
                case "@book": Box(l, -7.8f, -9.4f, 15.6f, 18.8f, 2.6f); Line(l, -3.6f, -4.4f, 3.6f, -4.4f); Line(l, -3.6f, 0, 3.6f, 0); Line(l, -3.6f, 4.4f, 0.8f, 4.4f); break;
                case "@chart": Bent(l, 2, false, -9, -9, -9, 9, 9, 9); Line(l, -4.6f, 3.8f, -1, -1.4f, 2.6f, 1.6f, 8.2f, -5.8f); break;
                case "@route":
                    Circle(l, -6.7f, 6.5f, 2.7f); Circle(l, 6.7f, -6.5f, 2.7f);
                    Line(l, -4, 6.5f, 4, 6.5f); Turn(l, 4, 3.25f, 3.25f, 90, -180); l.AddLine(4, 0, -4, 0); Turn(l, -4, -3.25f, 3.25f, 90, 180); l.AddLine(-4, -6.5f, 4, -6.5f);
                    break;
                case "@cloud": l.StartFigure(); Turn(l, -5, 3, 4.7f, 90, 165); Turn(l, 0.6f, -1.6f, 6, 193, 150); Turn(l, 5.6f, 3.4f, 4.3f, 285, 165); l.CloseFigure(); break;

                // the parts of a computer and what is connected to it
                case "@cpu":
                    Box(l, -6.4f, -6.4f, 12.8f, 12.8f, 2.6f); Box(l, -2.4f, -2.4f, 4.8f, 4.8f, 1);
                    foreach (float i in new[] { -3, 3 }) { Line(l, i, -9.6f, i, -6.4f); Line(l, i, 6.4f, i, 9.6f); Line(l, -9.6f, i, -6.4f, i); Line(l, 6.4f, i, 9.6f, i); }
                    break;
                case "@ram": Box(l, -9.8f, -6.6f, 19.6f, 9.8f, 2); foreach (float x in new[] { -5.2f, 0, 5.2f }) Line(l, x, -3.2f, x, -0.2f); foreach (float x in new[] { -6.6f, -2.2f, 2.2f, 6.6f }) Line(l, x, 3.2f, x, 7); break;
                case "@gpu": Line(l, -9.8f, -8.6f, -9.8f, 8.6f); Box(l, -9.8f, -5.8f, 19.4f, 10.8f, 2.2f); Circle(l, 3, -0.4f, 2.6f); Line(l, -5.2f, -2, -5.2f, 1.2f); Line(l, -5.4f, 5, -5.4f, 8.4f, 2.4f, 8.4f, 2.4f, 5); break;
                case "@disk": Box(l, -7.6f, -9.6f, 15.2f, 19.2f, 2.6f); Circle(l, 0, -2.4f, 4); Circle(d, 0, -2.4f, 1.2f); Line(l, -3.4f, 6, 0.6f, 6); Circle(d, 3.8f, 6, 1.15f); break;
                case "@board": Box(l, -9.4f, -9.4f, 18.8f, 18.8f, 2.6f); Box(l, -5.4f, -5.4f, 6, 6, 1); Line(l, 4.8f, -5.4f, 4.8f, 0.6f); Line(l, -5.4f, 5, 4.8f, 5); break;
                case "@screen": Box(l, -9.8f, -8.6f, 19.6f, 13.4f, 2.6f); Line(l, 0, 4.8f, 0, 8.8f); Line(l, -4.6f, 8.8f, 4.6f, 8.8f); break;
                case "@laptop": Box(l, -7.4f, -7.8f, 14.8f, 11.2f, 2.2f); Line(l, -9.8f, 7.6f, 9.8f, 7.6f); break;
                case "@port": Box(l, -9.8f, -5.4f, 19.6f, 10.8f, 2.6f); foreach (float x in new[] { -5.4f, -1.8f, 1.8f, 5.4f }) Line(l, x, -1.4f, x, 1.4f); break;
                case "@usb": Line(l, 0, 6.4f, 0, -9.6f); Line(l, -2.8f, -6.8f, 0, -9.8f, 2.8f, -6.8f); Bent(l, 2, false, 0, 4.4f, -5.6f, 0.4f, -5.6f, -2.4f); Bent(l, 2, false, 0, 1.2f, 5.6f, -2.8f, 5.6f, -4.4f); Circle(d, 0, 7.8f, 2.1f); Circle(d, -5.6f, -3.4f, 1.9f); Box(d, 3.8f, -7.6f, 3.6f, 3.6f, 0.4f); break;
                case "@mouse": Box(l, -6.2f, -9.6f, 12.4f, 19.2f, 6.1f); Line(l, 0, -5.8f, 0, -2.2f); break;
                case "@keyboard": Box(l, -9.8f, -6.4f, 19.6f, 12.8f, 2.6f); foreach (float x in new[] { -5.7f, -1.9f, 1.9f, 5.7f }) Circle(d, x, -2.2f, 1.15f); Line(l, -4.6f, 2.5f, 4.6f, 2.5f); break;
                case "@gamepad":
                    l.StartFigure();
                    l.AddLine(-4.6f, -6.6f, 4.6f, -6.6f); l.AddBezier(4.6f, -6.6f, 8.4f, -6.6f, 9.8f, -1.5f, 9.8f, 3.2f); l.AddBezier(9.8f, 3.2f, 9.8f, 7.8f, 6.2f, 7.8f, 4, 3.6f);
                    l.AddLine(4, 3.6f, -4, 3.6f); l.AddBezier(-4, 3.6f, -6.2f, 7.8f, -9.8f, 7.8f, -9.8f, 3.2f); l.AddBezier(-9.8f, 3.2f, -9.8f, -1.5f, -8.4f, -6.6f, -4.6f, -6.6f);
                    l.CloseFigure();
                    Line(l, -6, -1.6f, -2, -1.6f); Line(l, -4, -3.6f, -4, 0.4f); Circle(d, 2.7f, -0.4f, 1.2f); Circle(d, 5.5f, -2.8f, 1.2f);
                    break;
                case "@video": Box(l, -9.8f, -6.2f, 13, 12.4f, 2.6f); Bent(l, 1, false, 3.2f, -1.6f, 9.6f, -5.6f, 9.6f, 5.6f, 3.2f, 1.6f); break;
                case "@camera": Bent(l, 2.4f, true, -9.8f, -5.8f, -4.8f, -5.8f, -3, -8.8f, 3, -8.8f, 4.8f, -5.8f, 9.8f, -5.8f, 9.8f, 8.2f, -9.8f, 8.2f); Circle(l, 0, 0.9f, 3.7f); break;
                case "@sound": Bent(l, 1.4f, true, -9.6f, -3.4f, -5.8f, -3.4f, -0.4f, -8, -0.4f, 8, -5.8f, 3.4f, -9.6f, 3.4f); Arc(l, -0.4f, 0, 5, -42, 84); Arc(l, -0.4f, 0, 9.4f, -42, 84); break;
                case "@printer": Bent(l, 1.2f, false, -5, -4.4f, -5, -9.6f, 5, -9.6f, 5, -4.4f); Bent(l, 2.2f, false, -5, 5, -9.6f, 5, -9.6f, -4.4f, 9.6f, -4.4f, 9.6f, 5, 5, 5); Box(l, -5, 1.4f, 10, 8.2f, 1.2f); break;
                case "@bluetooth": Line(l, -5.4f, -5, 5.4f, 5, 0, 9.8f, 0, -9.8f, 5.4f, -5, -5.4f, 5); break;
                case "@sensor": l.StartFigure(); Turn(l, 0, -6.4f, 3.1f, 180, 180); Turn(l, 0, 4.9f, 4.7f, -49, 278); l.CloseFigure(); Line(l, 0, 5, 0, -2.4f); break;
            }
            return o;
        }
    }
}
