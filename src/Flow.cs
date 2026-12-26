using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace Wisp
{
    /// <summary>
    /// A text that changes without a jump. When only its numbers (or their units) change, what stays the same stays,
    /// the old figures leave as the new ones come in their place, and whatever stands after them glides over; other
    /// words fade out and in. The latest text wins: one that comes while a change is under way waits for its end.
    /// </summary>
    class FlowText
    {
        readonly Action changed;
        readonly object key = new object();
        string text = "", old = "", next;
        float t = 1;
        int head, tail, dir = 1;
        bool words;

        /// <summary>How far other words slide while they fade, in design pixels (0: they stay in place).</summary>
        public int Slide;

        public FlowText(Action changed) { this.changed = changed; }

        /// <summary>What it says now (or is about to).</summary>
        public string Text { get { return next ?? text; } }

        public void Set(string value, bool animate)
        {
            value = value ?? "";
            if (!animate)
            {
                Anim.Cancel(key);
                bool same = t >= 1 && value == text;
                text = value;
                next = null;
                t = 1;
                if (!same) changed();
                return;
            }
            if (value == Text) return;
            if (t < 1) { next = value == text ? null : value; return; }
            Begin(value);
        }

        /// <summary>Ends a change at once (a picture of the control is taken).</summary>
        public void Settle() { if (t < 1) Set(Text, false); }

        void Begin(string value)
        {
            old = text;
            text = value;
            words = old.Length == 0 || value.Length == 0 || !Akin(old, value);
            head = tail = 0;
            if (!words)
            {
                int max = Math.Min(old.Length, value.Length);
                while (head < max && old[head] == value[head]) head++;
                while (tail < max - head && old[old.Length - 1 - tail] == value[value.Length - 1 - tail]) tail++;
                dir = value.Length != old.Length ? (value.Length > old.Length ? 1 : -1) : string.CompareOrdinal(value, old) >= 0 ? 1 : -1;
            }
            t = 0;
            Anim.Run(key, words ? 320 : 240, v =>
            {
                t = v;
                changed();
            }, () =>
            {
                if (next == null) return;
                string n = next;
                next = null;
                if (n != text) Begin(n);
            }, x => x);
        }

        /// <summary>The same words with other numbers, or with something added at the end ("Remove" → "Remove (2)").</summary>
        static bool Akin(string a, string b)
        {
            if (Anim.OnlyNumbersDiffer(a, b)) return true;
            string s = a.Length < b.Length ? a : b, l = a.Length < b.Length ? b : a;
            return l.StartsWith(s, StringComparison.Ordinal) && !char.IsLetterOrDigit(l[s.Length]);
        }

        internal static float Smooth(float a, float b, float t)
        {
            float x = Math.Max(0, Math.Min(1, (t - a) / (b - a)));
            return x * x * (3 - 2 * x);
        }

        const TextFormatFlags Plain = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;

        /// <summary>With the spaces at its end, which Windows leaves out of a measure.</summary>
        static int Wide(string s, Font f)
        {
            return s.Length == 0 ? 0 : TextDraw.MeasureText(s + "|", f, Size.Empty, Plain).Width - TextDraw.MeasureText("|", f, Size.Empty, Plain).Width;
        }

        /// <summary>How wide it is at this moment.</summary>
        public float Width(Font f)
        {
            float now = TextDraw.MeasureText(text, f, Size.Empty, Plain).Width;
            return t >= 1 || old.Length == 0 ? now : Anim.Lerp(TextDraw.MeasureText(old, f, Size.Empty, Plain).Width, now, Anim.SineInOut(t));
        }

        /// <summary>back: the plain colour under the text.</summary>
        public void Draw(Graphics g, Font f, Rectangle r, Color fore, Color back, TextFormatFlags flags)
        {
            if (t >= 1 || TextDraw.Looking != null) { TextDraw.DrawText(g, text, f, r, fore, flags); return; }
            bool wrapped = (flags & TextFormatFlags.WordBreak) != 0 && (text.IndexOf('\n') >= 0 || old.IndexOf('\n') >= 0 || Wide(text, f) > r.Width || Wide(old, f) > r.Width);
            if (words)
            {
                // Out, then in: the two texts never overlap.
                int d = Theme.S(Slide), up = (int)Math.Round(d * Anim.SineInOut(t));
                if (t < 0.5f) TextDraw.DrawText(g, old, f, new Rectangle(r.X, r.Y - up, r.Width, r.Height), Anim.Blend(back, fore, 1 - Smooth(0, 0.5f, t)), flags);
                else TextDraw.DrawText(g, text, f, new Rectangle(r.X, r.Y + d - up, r.Width, r.Height), Anim.Blend(back, fore, Smooth(0.5f, 1, t)), flags);
                return;
            }
            string first = text.Substring(0, head), last = text.Substring(text.Length - tail);
            string from = old.Substring(head, old.Length - head - tail), to = text.Substring(head, text.Length - head - tail);
            float e = Anim.SineInOut(t);
            int wh = Wide(first, f), wt = Wide(last, f);
            float mid = Anim.Lerp(Wide(from, f), Wide(to, f), e), total = wh + mid + wt;
            if (wrapped || total > r.Width) { TextDraw.DrawText(g, text, f, r, fore, flags); return; }

            float x = r.X;
            if ((flags & TextFormatFlags.HorizontalCenter) != 0) x += (r.Width - total) / 2;
            else if ((flags & TextFormatFlags.Right) != 0) x += r.Width - total;
            var one = flags & ~(TextFormatFlags.HorizontalCenter | TextFormatFlags.Right | TextFormatFlags.EndEllipsis | TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl) | TextFormatFlags.SingleLine;
            Action<string, float, float, float> put = (s, at, dy, a) =>
            {
                if (s.Length > 0 && a > 0.01f)
                    TextDraw.DrawText(g, s, f, new Rectangle((int)Math.Round(at), r.Y + (int)Math.Round(dy), Wide(s, f) + Theme.S(4), r.Height), Anim.Blend(back, fore, a), one);
            };
            float step = Math.Max(3, f.Height * 0.36f) * dir;
            put(first, x, 0, 1);
            put(from, x + wh, -step * e, 1 - Smooth(0, 0.6f, t));
            put(to, x + wh, step * (1 - e), Smooth(0.35f, 1, t));
            put(last, x + wh + mid, 0, 1);
        }
    }

    /// <summary>
    /// The large number in the ring. Every figure has a place of its own (ones, tens, tenths, the letters of the unit):
    /// a new figure flows in from below as the old one leaves upwards (the other way when the number falls), a place
    /// that appears opens its room as it fades in, so nothing jumps when 9 becomes 10 or MB turn into GB.
    /// Drawn as outlines: they stand between the pixels while they move.
    /// </summary>
    class RollingNumber : IDisposable
    {
        class Figure
        {
            public char C;
            public double Start;
            public float A0, A1, Y0, Y1;   // how much of it is seen, how far it is from its line (in line heights)
        }

        class Place
        {
            public readonly List<Figure> Figures = new List<Figure>();
            public Figure Now;
            public char Room = '0';        // the letter whose width it takes
            public float From, Px;         // the width it had when it began to change, and has now (as drawn)
            public bool Open;
            public double Start;
        }

        /// <summary>How long a figure takes.</summary>
        public const int Ms = 360;

        readonly SortedDictionary<int, Place> places = new SortedDictionary<int, Place>();
        readonly Dictionary<char, GraphicsPath> shapes = new Dictionary<char, GraphicsPath>();
        readonly Dictionary<char, float> widths = new Dictionary<char, float>();
        Font shapesOf;
        float em;
        string text = "";
        double last = -1e9;

        public string Text { get { return text; } }

        /// <summary>Since when it stands still (ms; negative while figures move).</summary>
        public double Still { get { return Anim.FrameNow - last - Ms; } }

        public bool Moving { get { return Still < 0; } }

        /// <summary>Which place a character of the text stands in: tens before ones before tenths before the unit, its letters counted from the end.</summary>
        static List<KeyValuePair<int, char>> Split(string s)
        {
            var list = new List<KeyValuePair<int, char>>();
            int space = s.IndexOf('\u00A0');
            string num = space < 0 ? s : s.Substring(0, space), unit = space < 0 ? "" : s.Substring(space + 1);
            int point = num.IndexOfAny(new[] { ',', '.' }), whole = point < 0 ? num.Length : point;
            for (int i = 0; i < num.Length; i++)
                list.Add(new KeyValuePair<int, char>(!char.IsDigit(num[i]) && i != point ? 60 + i : i < whole ? 10 - (whole - i) : 10 + (i - whole), num[i]));
            if (unit.Length > 0) list.Add(new KeyValuePair<int, char>(80, '\u00A0'));
            for (int i = 0; i < unit.Length; i++) list.Add(new KeyValuePair<int, char>(100 - (unit.Length - i), unit[i]));
            return list;
        }

        static float Part(double start) { return Anim.SineInOut((float)((Anim.FrameNow - start) / Ms)); }

        static float Alpha(Figure f) { return Anim.Lerp(f.A0, f.A1, Part(f.Start)); }
        static float Rise(Figure f) { return Anim.Lerp(f.Y0, f.Y1, Part(f.Start)); }
        float Wide(Graphics g, Place p) { return p.Px = Anim.Lerp(p.From, p.Open ? WidthOf(g, p.Room) : 0, Part(p.Start)); }

        static void Resize(Place p, char room, bool open, double now)
        {
            if (p.Open == open && p.Room == room) return;
            p.From = p.Px;
            p.Room = room;
            p.Open = open;
            p.Start = now;
        }

        /// <summary>rises: the number has become larger. True when something moves now.</summary>
        public bool Set(string value, bool rises, bool animate)
        {
            if (value == text) return false;
            text = value;
            double now = Anim.FrameNow;
            var want = Split(value);
            if (!animate)
            {
                places.Clear();
                last = -1e9;
                foreach (var kv in want)
                {
                    var f = new Figure { C = kv.Value, Start = -1e9, A0 = 1, A1 = 1 };
                    var p = new Place { Now = f, Room = char.IsDigit(kv.Value) ? '0' : kv.Value, Open = true, Start = -1e9 };
                    p.Figures.Add(f);
                    places[kv.Key] = p;
                }
                return false;
            }
            last = now;
            float side = rises ? 1 : -1;
            var kept = new HashSet<int>(want.Select(k => k.Key));
            foreach (var kv in want)
            {
                Place p;
                if (!places.TryGetValue(kv.Key, out p)) places[kv.Key] = p = new Place { Start = now };
                Resize(p, char.IsDigit(kv.Value) ? '0' : kv.Value, true, now);
                if (p.Now != null && p.Now.C == kv.Value) continue;
                Leave(p, side, now);
                p.Now = new Figure { C = kv.Value, Start = now, A1 = 1, Y0 = side };
                p.Figures.Add(p.Now);
            }
            foreach (var kv in places)
            {
                if (kept.Contains(kv.Key) || !kv.Value.Open) continue;
                Leave(kv.Value, side, now);
                Resize(kv.Value, kv.Value.Room, false, now);
            }
            return true;
        }

        /// <summary>Everything at its place at once.</summary>
        public void Settle()
        {
            string s = text;
            if (!Moving) return;
            text = "";
            Set(s, true, false);
        }

        /// <summary>The figure in a place goes, from where it is at this moment.</summary>
        static void Leave(Place p, float side, double now)
        {
            var f = p.Now;
            p.Now = null;
            if (f == null) return;
            float a = Alpha(f), y = Rise(f);
            f.A0 = a; f.A1 = 0;
            f.Y0 = y; f.Y1 = -side;
            f.Start = now;
        }

        void Shape(Graphics g, Font font)
        {
            float px = font.SizeInPoints * g.DpiY / 72f;
            if (ReferenceEquals(shapesOf, font) && px == em) return;
            foreach (var p in shapes.Values) p.Dispose();
            shapes.Clear();
            widths.Clear();
            shapesOf = font;
            em = px;
        }

        GraphicsPath PathOf(char c)
        {
            GraphicsPath p;
            if (shapes.TryGetValue(c, out p)) return p;
            shapes[c] = p = new GraphicsPath();
            p.AddString(c.ToString(), shapesOf.FontFamily, (int)shapesOf.Style, em, PointF.Empty, StringFormat.GenericTypographic);
            return p;
        }

        float WidthOf(Graphics g, char c)
        {
            // (All figures take the same room: nothing trembles while they change.)
            if (char.IsDigit(c)) c = '0';
            float w;
            if (widths.TryGetValue(c, out w)) return w;
            using (var f = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormat.GenericTypographic.FormatFlags | StringFormatFlags.MeasureTrailingSpaces })
            using (var px = new Font(shapesOf.FontFamily, em, shapesOf.Style, GraphicsUnit.Pixel))
                widths[c] = w = g.MeasureString(c.ToString(), px, PointF.Empty, f).Width;
            return w;
        }

        /// <summary>Drawn in the middle of the rectangle.</summary>
        public void Draw(Graphics g, Font font, Rectangle r, Color color)
        {
            if (TextDraw.Looking != null || places.Count == 0) return;
            Shape(g, font);
            var gone = new List<int>();
            float total = 0;
            foreach (var kv in places)
            {
                var p = kv.Value;
                p.Figures.RemoveAll(f => f.A1 == 0 && Anim.FrameNow >= f.Start + Ms);
                if (p.Figures.Count == 0 && !p.Open && Anim.FrameNow >= p.Start + Ms) { gone.Add(kv.Key); continue; }
                total += Wide(g, p);
            }
            foreach (int k in gone) places.Remove(k);
            if (TextDraw.Drawn != null) TextDraw.Drawn(g, text, r, color, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);

            var fam = shapesOf.FontFamily;
            float ascent = em * fam.GetCellAscent(shapesOf.Style) / fam.GetEmHeight(shapesOf.Style);
            float top = TextDraw.Baseline(font, r.Height) - ascent + r.Y, step = em * 0.62f, x = r.X + (r.Width - total) / 2;
            if (!Moving) x = (float)Math.Round(x * 2) / 2;
            var was = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            foreach (var p in places.Values)
            {
                float room = p.Px;
                foreach (var f in p.Figures)
                {
                    float a = Alpha(f), w = WidthOf(g, f.C), size = 0.82f + 0.18f * a;
                    if (a < 0.01f || f.C == '\u00A0') continue;
                    using (var m = new Matrix())
                    using (var b = new SolidBrush(Color.FromArgb((int)(255 * a), color)))
                    {
                        // Around the middle of its place, a little smaller while it is not quite there.
                        float cx = x + room / 2, cy = top + em * 0.7f + Rise(f) * step;
                        m.Translate(cx, cy);
                        m.Scale(size, size);
                        m.Translate(-w / 2, -em * 0.7f);
                        using (var path = (GraphicsPath)PathOf(f.C).Clone())
                        {
                            path.Transform(m);
                            g.FillPath(b, path);
                        }
                    }
                }
                x += room;
            }
            g.Restore(was);
        }

        public void Dispose()
        {
            foreach (var p in shapes.Values) p.Dispose();
            shapes.Clear();
            shapesOf = null;
        }
    }

    /// <summary>Moves a control to its new place instead of putting it there at once.</summary>
    static class Glide
    {
        class Way { public Rectangle To; public readonly object Key = new object(); }
        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, Way> ways = new System.Runtime.CompilerServices.ConditionalWeakTable<Control, Way>();

        /// <summary>smooth: something in the page has changed (not the window's size).</summary>
        public static void To(Control c, Rectangle to, bool smooth = true, int ms = 220)
        {
            var w = ways.GetOrCreateValue(c);
            bool moving = w.To != Rectangle.Empty && w.To != c.Bounds;
            if (!smooth || !c.Visible || !c.IsHandleCreated || c.Width == 0 || Page.Dragged)
            {
                if (moving) Anim.Cancel(w.Key);
                w.To = to;
                if (c.Bounds != to) c.Bounds = to;
                return;
            }
            if (moving && w.To == to) return;
            w.To = to;
            var from = c.Bounds;
            if (from == to) { Anim.Cancel(w.Key); return; }
            Anim.Run(w.Key, ms, t => c.Bounds = new Rectangle(
                (int)Math.Round(Anim.Lerp(from.X, to.X, t)), (int)Math.Round(Anim.Lerp(from.Y, to.Y, t)),
                (int)Math.Round(Anim.Lerp(from.Width, to.Width, t)), (int)Math.Round(Anim.Lerp(from.Height, to.Height, t))), null, Anim.SineInOut);
        }

        /// <summary>Where it stands, or is on the way to.</summary>
        public static Rectangle Place(Control c)
        {
            Way w;
            return ways.TryGetValue(c, out w) && w.To != Rectangle.Empty ? w.To : c.Bounds;
        }
    }
}
