using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace Wisp
{
    /// <summary>
    /// The card that rises next to a row the pointer rests on: the row's text in full, in the app's colours, with a
    /// coloured edge for how it looks. The pointer passes through it to the list underneath.
    /// </summary>
    class HoverCard : SkinControl, IFloating
    {
        readonly Tweened show;
        Action next;
        Rectangle forRow;
        string title = "", hint = "";
        readonly List<Tuple<string, Color, Font>> lines = new List<Tuple<string, Color, Font>>();
        Color edge;
        bool hiding;
        /// <summary>How far in from the row's left edge the card stands (design pixels).</summary>
        public int Inset = 88;

        public HoverCard()
        {
            // Painted once; Windows blends it in and out, and the list under it is not painted again.
            show = new Tweened(() => Layer.Alpha(this, show.Value));
            Visible = false;
        }

        protected override CreateParams CreateParams
        {
            get { var p = base.CreateParams; p.ExStyle |= Layer.Style; return p; }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Layer.Alpha(this, show.Value);
        }

        protected override void WndProc(ref Message m)
        {
            // WM_NCHITTEST → HTTRANSPARENT: the list under the card keeps the pointer (no hover flicker).
            if (m.Msg == 0x84) { m.Result = (IntPtr)(-1); return; }
            // On its way out: not in the picture of what was there.
            if (m.Msg == 0x317 /* WM_PRINT */ && (hiding || show.Value < 0.5f)) return;
            base.WndProc(ref m);
        }

        int Pad { get { return S(14); } }

        static int TextHeight(string text, Font font, int width)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            return TextDraw.MeasureText(text, font, new Size(width, 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Height;
        }

        /// <summary>
        /// Shows the card for a row drawn at <paramref name="row"/> (the parent's coordinates), below it, or above when
        /// there is no room below inside <paramref name="area"/>.
        /// </summary>
        public void Open(string title, IEnumerable<Tuple<string, Color, Font>> content, string hint, Color edge, Rectangle row, Rectangle area)
        {
            var kept = content.ToList();
            // What is cut under the pointer is told whole in the same card.
            Rectangle place;
            string cut = FullText.Under(FindForm(), out place);
            if (cut != null && !Says(cut, title, kept)) kept.Insert(0, Tuple.Create(cut, Theme.Current.Text, Theme.UiFont));
            var other = Now;
            if (other != null && other != this) other.Close();
            latest = this;
            if (Visible && !hiding && row == forRow && next == null) { Fill(title, kept, hint, edge, row, area, true); return; }
            if (!Visible) { show.Set(0); Fill(title, kept, hint, edge, row, area, false); Visible = true; BringToFront(); hiding = false; show.To(1, 160); return; }
            // From one place to another: it goes out here and comes in there, it never leaps across.
            bool going = next != null;
            hiding = false;
            next = () => Fill(title, kept, hint, edge, row, area, false);
            if (!going) show.To(0, 120, () => { var n = next; next = null; if (n == null) return; n(); BringToFront(); show.To(1, 150); });
        }

        static HoverCard latest;
        /// <summary>The card that is up now, in whatever window; null when there is none.</summary>
        public static HoverCard Now { get { return latest != null && !latest.IsDisposed && latest.Up ? latest : null; } }

        static bool Says(string text, string title, IEnumerable<Tuple<string, Color, Font>> content)
        {
            return (title ?? "").Contains(text) || content.Any(l => l.Item1 != null && l.Item1.Contains(text));
        }

        /// <summary>One more line in a card that is up already: the whole of a text cut under the pointer.</summary>
        public void Add(string text)
        {
            if (!Up || next != null || Says(text, title, lines)) return;
            var kept = lines.ToList();
            kept.Insert(0, Tuple.Create(text, Theme.Current.Text, Theme.UiFont));
            Fill(title, kept, hint, edge, forRow, forArea, true);
        }

        Rectangle forArea;

        void Fill(string title, List<Tuple<string, Color, Font>> content, string hint, Color edge, Rectangle row, Rectangle area, bool same)
        {
            forRow = row;
            forArea = area;
            this.title = title ?? "";
            this.hint = hint ?? "";
            this.edge = edge;
            lines.Clear();
            lines.AddRange(content.Where(l => !string.IsNullOrEmpty(l.Item1)));
            // As wide as the longest line needs (within limits): a short note gets a small card.
            int natural = MeasureWidth(this.title, Theme.UiBold);
            foreach (var l in lines)
                foreach (var part in l.Item1.Split('\n')) natural = Math.Max(natural, MeasureWidth(part, l.Item3));
            if (this.hint.Length > 0) natural = Math.Max(natural, Math.Min(MeasureWidth(this.hint, Theme.SmallFont), S(360)));
            int w = Math.Min(Math.Min(S(460), area.Width - S(24)), Math.Max(this.lines.Count > 0 && Inset > 0 ? S(260) : 0, natural + Pad * 2 + S(8)));
            int inner = w - Pad * 2 - S(4);
            int h = Pad + TextHeight(this.title, Theme.UiBold, inner) - (this.title.Length == 0 ? S(6) : 0);
            foreach (var l in lines) h += S(6) + TextHeight(l.Item1, l.Item3, inner);
            if (this.hint.Length > 0) h += S(10) + TextHeight(this.hint, Theme.SmallFont, inner);
            h += Pad;
            // New numbers in the same card: it may grow, but does not breathe with every digit.
            if (same) { w = Math.Max(w, Width); h = Math.Max(h, Height); }
            int x = Math.Max(area.X + S(12), Math.Min(row.X + S(Inset), area.Right - w - S(12)));
            int gap = S(Inset > 0 ? 2 : 6), below = row.Bottom + gap, above = row.Top - h - gap;
            int y = below + h <= area.Bottom - S(6) || above < area.Top ? below : above;
            y = Math.Max(area.Top + S(4), Math.Min(y, area.Bottom - h - S(4)));
            var at = new Rectangle(x, y, w, h);
            if (at.Size != Size || Region == null)
            {
                var old = Region;
                using (var path = Theme.RoundRect(new RectangleF(0, 0, w, h), S(10))) Region = new Region(path);
                if (old != null) old.Dispose();
            }
            if (at != Bounds) Bounds = at;
            Invalidate();
        }

        /// <summary>Up and staying: the next one follows it at once. (One that is going out does not count.)</summary>
        public bool Up { get { return Visible && !hiding; } }

        public void Close()
        {
            if (hiding) return;
            next = null;
            // (What it stands on has gone already: without this it would come back together with that.)
            if (!Visible) { Visible = false; return; }
            hiding = true;
            show.To(0, 120, () => { if (hiding) { Visible = false; hiding = false; } });
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            var g = e.Graphics;
            const float a = 1;
            Color bg = Anim.Blend(p.SurfaceAlt, p.Accent, p.IsDark ? 0.05f : 0.025f);
            g.Clear(bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Theme.RoundRect(new RectangleF(0.5f, 0.5f, Width - 1, Height - 1), S(10)))
            using (var pen = new Pen(Anim.Blend(bg, Anim.Blend(p.Border, edge, 0.55f), a)))
                g.DrawPath(pen, path);
            // How the row looks: a bar on the left edge.
            Theme.FillRound(g, Anim.Blend(bg, edge, a), new RectangleF(S(5), Pad, S(3), Height - Pad * 2), S(2));
            int x = Pad + S(4), w = Width - x - Pad, y = Pad;
            var wrap = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
            int th = TextHeight(title, Theme.UiBold, w);
            TextDraw.DrawText(g, title, Theme.UiBold, new Rectangle(x, y, w, th), Anim.Blend(bg, p.Text, a), wrap);
            y += th - (title.Length == 0 ? S(6) : 0);
            foreach (var l in lines)
            {
                int lh = TextHeight(l.Item1, l.Item3, w);
                y += S(6);
                TextDraw.DrawText(g, l.Item1, l.Item3, new Rectangle(x, y, w, lh), Anim.Blend(bg, l.Item2, a), wrap);
                y += lh;
            }
            if (hint.Length > 0)
            {
                y += S(10);
                int hh = TextHeight(hint, Theme.SmallFont, w);
                TextDraw.DrawText(g, hint, Theme.SmallFont, new Rectangle(x, y, w, hh), Anim.Blend(bg, p.AccentInk, a), wrap);
            }
        }
    }
}
