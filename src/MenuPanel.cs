using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace Wisp
{
    /// <summary>The button of the main menu: three lines that turn into a cross while the menu is open.</summary>
    class MenuButton : SkinControl, IScalable
    {
        readonly Tweened hover, turn;

        public MenuButton()
        {
            UseKeyboard();
            Cursor = Cursors.Hand;
            Font = Theme.LeadBold;
            hover = new Tweened(Invalidate);
            turn = new Tweened(Invalidate);
            ApplyScale();
        }

        bool compact;
        /// <summary>Only the lines, without the word.</summary>
        public bool Compact { get { return compact; } set { if (compact != value) { compact = value; ApplyScale(); } } }

        public void ApplyScale() { Size = new Size(compact ? S(46) : FullWidth, S(42)); Invalidate(); }

        public int FullWidth { get { return S(18) + S(Half) * 2 + S(11) + L.Widest(Text, t => MeasureWidth(t, Font)) + S(18); } }

        /// <summary>Half of a line of the sign.</summary>
        const int Half = 9;

        /// <summary>The letters of its word: those of the tabs.</summary>
        public void Write(Font f)
        {
            if (Font == f) return;
            Font = f;
            ApplyScale();
        }

        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); ApplyScale(); }

        public bool Open { set { if (turn.Goal != (value ? 1 : 0)) turn.To(value ? 1 : 0, 250); } }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover.To(1, 120); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover.To(0, 160); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            var g = e.Graphics;
            Color pb = ParentBg;
            g.Clear(pb);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float h = hover.Value, t = Anim.SineInOut(turn.Value);
            Color fill = Anim.Blend(Anim.Blend(p.SurfaceAlt, p.Hover, h), p.Accent, t * (p.IsDark ? 0.18f : 0.1f));
            var r = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
            Theme.FillRound(g, fill, r, S(8));
            Theme.DrawRound(g, Anim.Blend(p.Border, p.Accent, Math.Max(t, h * 0.5f)), r, S(8));
            if (FocusRing) DrawFocus(g, new RectangleF(0, 0, Width, Height), S(8));
            // The lines and the word stand in the middle together, by the width of the word as it is written now.
            float half = S(Half), gap = S(6), word = MeasureWidth(Text, Font);
            float left = compact ? Width / 2f - half : (float)Math.Round((Width - (half * 2 + S(11) + word)) / 2), cx = left + half, cy = Height / 2f;
            // The outer lines come to the middle and turn; the middle one goes.
            using (var pen = new Pen(Anim.Blend(p.Text, p.Accent, t), Math.Max(1.7f, S(2) * 0.95f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                float a = (float)(Math.PI / 4 * t), len = half * (1 - 0.12f * t), dx = (float)Math.Cos(a) * len, dy = (float)Math.Sin(a) * len, off = gap * (1 - t);
                g.DrawLine(pen, cx - dx, cy - off - dy, cx + dx, cy - off + dy);
                g.DrawLine(pen, cx - dx, cy + off + dy, cx + dx, cy + off - dy);
                if (t < 0.95f) using (var mid = new Pen(Anim.Blend(p.Text, fill, t), pen.Width) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawLine(mid, cx - half * (1 - t), cy, cx + half * (1 - t), cy);
            }
            if (!compact) TextDraw.DrawText(g, Text, Font, new RectangleF(left + half * 2 + S(11), 0, word + 2, Height), p.Text, TextLeft);
        }
    }

    /// <summary>One line of the menu.</summary>
    class MenuRow
    {
        public string Key = "", Text = "", Glyph = "";
        /// <summary>A choice between a few: their names, the one picked now, what picking does.</summary>
        public string[] Options;
        public Func<int> Picked;
        public Action<int> Pick;
        /// <summary>The choices under the name, across the whole width.</summary>
        public bool Below;
        /// <summary>A switch: how it is now (Do turns it).</summary>
        public Func<bool> On;
        public Action Do;
        /// <summary>A thin line between two groups.</summary>
        public bool Line;
    }

    /// <summary>
    /// The main menu: a card of the app's own under its button. Choices and switches change in place and it stays open; a
    /// command closes it. A click elsewhere, Esc or another window closes it too.
    /// </summary>
    class MenuPanel : SkinControl, IFloating, IScalable, IAccessParts, IMessageFilter
    {
        /// <summary>What it shows, asked anew each time (the language and the settings may have changed).</summary>
        public Func<List<MenuRow>> Rows;
        /// <summary>Its upper right corner, and how much height there is.</summary>
        public Func<Rectangle> Room;
        public Control Button;
        public event Action Closed;

        class Part { public MenuRow Row; public int Option = -1; public Rectangle R; }

        List<MenuRow> rows = new List<MenuRow>();
        readonly List<Rectangle> places = new List<Rectangle>();
        readonly List<Part> parts = new List<Part>();
        readonly Dictionary<string, Tweened> tweens = new Dictionary<string, Tweened>();
        readonly Tweened show, enter;
        int hover = -1, focus = -1;
        bool closing;

        public MenuPanel()
        {
            UseKeyboard();
            Visible = false;
            show = new Tweened(() => Layer.Alpha(this, show.Value));
            enter = new Tweened(Invalidate, 1);
        }

        protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= Layer.Style; return p; } }
        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Layer.Alpha(this, show.Value); }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x317 /* WM_PRINT */ && closing) return;   // on its way out: not in the picture
            if (m.Msg == 0x84 /* WM_NCHITTEST */ && closing) { m.Result = (IntPtr)(-1); return; }   // and not in the way of a click
            base.WndProc(ref m);
        }

        public bool IsOpen { get { return Visible && !closing; } }

        public void Toggle() { if (IsOpen) Close(true); else Open(); }

        void Open()
        {
            Refresh(false);
            closing = false;
            SetHover(-1);
            focus = -1;
            // Reopened on its way out: it goes on from where it is.
            if (!Visible)
            {
                foreach (var part in parts) TweenOf(KeyOf(part)).Set(0);
                show.Set(0);
                enter.Set(0);
            }
            Visible = true;
            BringToFront();
            Focus();
            Update();
            show.To(1, 170);
            enter.To(1, 310);
            Application.RemoveMessageFilter(this);
            Application.AddMessageFilter(this);
        }

        public void Close(bool back = false)
        {
            if (!IsOpen) return;
            closing = true;
            Application.RemoveMessageFilter(this);
            if (back && Button != null && ContainsFocus) Button.Focus();
            show.To(0, 140, () => { if (closing) { Visible = false; closing = false; } });
            var c = Closed;
            if (c != null) c();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) Application.RemoveMessageFilter(this);
            base.Dispose(disposing);
        }

        public bool PreFilterMessage(ref Message m)
        {
            // Any button of the mouse, in the window or on its frame.
            if (m.Msg != 0x201 && m.Msg != 0x204 && m.Msg != 0x207 && m.Msg != 0xA1 && m.Msg != 0xA4) return false;
            if (m.HWnd == Handle || (Button != null && m.HWnd == Button.Handle)) return false;
            Close();
            return false;
        }

        /// <summary>The same menu with what has changed in it.</summary>
        public void Refresh(bool repaint = true)
        {
            if (Rows == null || Room == null) return;
            rows = Rows();
            Place();
            if (repaint) Invalidate();
        }

        public void ApplyScale() { if (Visible) Refresh(); }

        // ---------- layout ----------

        int Pad { get { return S(8); } }

        void Place()
        {
            var room = Room();
            int w = Math.Min(S(400), room.Width);
            // Every name whole: as wide as the longest one needs.
            foreach (var r in rows.Where(r => !r.Line))
                w = Math.Max(w, Math.Min(room.Width, S(48) + MeasureWidth(r.Text, Font) + (r.On != null ? S(68) : r.Options != null && !r.Below ? OptionsWidth(r) + S(28) : S(20))));
            int line = S(13), row = S(40), units = rows.Sum(r => r.Line ? 0 : r.Below ? 2 : 1), fixedH = Pad * 2 + rows.Count(r => r.Line) * line;
            // A low window: closer together, nothing left out.
            row = Math.Max(S(28), Math.Min(row, (room.Height - fixedH) / Math.Max(1, units)));
            places.Clear();
            parts.Clear();
            int y = Pad;
            foreach (var r in rows)
            {
                int h = r.Line ? line : r.Below ? row * 2 : row;
                var at = new Rectangle(Pad, y, w - Pad * 2, h);
                places.Add(at);
                y += h;
                if (r.Line) continue;
                if (r.Options == null) { parts.Add(new Part { Row = r, R = at }); continue; }
                int oh = Math.Min(S(30), row - S(4)), total = r.Below ? at.Width - S(24) : OptionsWidth(r), x = r.Below ? at.X + S(12) : at.Right - S(8) - total, top = r.Below ? at.Y + row + (row - oh) / 2 - S(2) : at.Y + (h - oh) / 2;
                int sum = r.Options.Sum(o => MeasureWidth(o, Font) + S(20)), used = 0;
                for (int i = 0; i < r.Options.Length; i++)
                {
                    int ow = i == r.Options.Length - 1 ? total - used : r.Below ? (int)((MeasureWidth(r.Options[i], Font) + S(20)) * (total / (float)sum)) : MeasureWidth(r.Options[i], Font) + S(20);
                    parts.Add(new Part { Row = r, Option = i, R = new Rectangle(x + used, top, ow, oh) });
                    used += ow;
                }
            }
            var b = new Rectangle(room.Right - w, room.Top, w, y + Pad);
            if (b.Size != Size || Region == null)
            {
                var old = Region;
                using (var path = Theme.RoundRect(new RectangleF(0, 0, b.Width, b.Height), S(12))) Region = new Region(path);
                if (old != null) old.Dispose();
            }
            if (b != Bounds) Bounds = b;
        }

        static int OptionsWidth(MenuRow r) { return r.Options.Sum(o => MeasureWidth(o, Theme.UiFont) + S(20)); }

        // ---------- input ----------

        int HitTest(Point pt)
        {
            for (int i = 0; i < parts.Count; i++) if (parts[i].R.Contains(pt)) return i;
            return -1;
        }

        static string KeyOf(Part p) { return p.Row.Key + "|" + p.Option; }

        Tweened TweenOf(string key, float initial = 0)
        {
            Tweened t;
            if (!tweens.TryGetValue(key, out t)) tweens[key] = t = new Tweened(Invalidate, initial);
            return t;
        }

        void SetHover(int i)
        {
            if (i == hover) return;
            if (hover >= 0 && hover < parts.Count) TweenOf(KeyOf(parts[hover])).To(0, 150);
            hover = i;
            if (i >= 0) TweenOf(KeyOf(parts[i])).To(1, 100);
            Cursor = i >= 0 ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); SetHover(HitTest(e.Location)); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); SetHover(-1); }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left || !IsOpen) return;
            int i = HitTest(e.Location);
            if (i >= 0) PartDo(i);
        }

        protected override bool IsInputKey(Keys key) { return (key & Keys.KeyCode) == Keys.Tab || key == Keys.Up || key == Keys.Down || key == Keys.Left || key == Keys.Right || key == Keys.Escape || base.IsInputKey(key); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) { e.Handled = e.SuppressKeyPress = true; Close(true); return; }
            // Tab stays inside: behind the menu there is nothing to go to while it is open.
            int step = e.KeyCode == Keys.Tab ? (e.Shift ? -1 : 1) : e.KeyCode == Keys.Down || e.KeyCode == Keys.Right ? 1 : e.KeyCode == Keys.Up || e.KeyCode == Keys.Left ? -1 : 0;
            if (step != 0 && parts.Count > 0)
            {
                focus = focus < 0 ? (step > 0 ? 0 : parts.Count - 1) : (focus + step + parts.Count) % parts.Count;
                SetHover(focus);
                Invalidate();
                AccessibilityNotifyClients(AccessibleEvents.Focus, focus);
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }

        public override void Press() { if (focus >= 0) PartDo(focus); }

        public override AccessibleRole AccessRole { get { return AccessibleRole.MenuPopup; } }
        public override string AccessName { get { return L.T("Меню", "Menu"); } }
        public int PartCount { get { return parts.Count; } }
        public string PartName(int i) { var p = parts[i]; return p.Option < 0 ? p.Row.Text : p.Row.Text + ": " + p.Row.Options[p.Option]; }
        public Rectangle PartRect(int i) { return parts[i].R; }
        public AccessibleRole PartRole(int i) { return parts[i].Option >= 0 ? AccessibleRole.RadioButton : parts[i].Row.On != null ? AccessibleRole.CheckButton : AccessibleRole.MenuItem; }
        public AccessibleStates PartState(int i)
        {
            var p = parts[i];
            return (p.Option >= 0 ? p.Row.Picked() == p.Option : p.Row.On != null && p.Row.On()) ? AccessibleStates.Checked : AccessibleStates.None;
        }
        public int PartFocused { get { return focus; } }

        public void PartDo(int i)
        {
            if (i < 0 || i >= parts.Count) return;
            var p = parts[i];
            if (p.Option >= 0) { if (p.Row.Picked() != p.Option) p.Row.Pick(p.Option); }
            else
            {
                if (p.Row.On == null) Close(true);
                p.Row.Do();
            }
            if (IsOpen) Refresh();
        }

        // ---------- painting ----------

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            var g = e.Graphics;
            Color bg = p.IsDark ? Anim.Blend(p.Surface, p.SurfaceAlt, 0.55f) : p.Surface;
            g.Clear(bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Theme.RoundRect(new RectangleF(0.5f, 0.5f, Width - 1, Height - 1), S(12)))
            using (var pen = new Pen(Anim.Blend(p.Border, p.Accent, 0.35f)))
                g.DrawPath(pen, path);
            for (int i = 0; i < rows.Count; i++)
            {
                var r = rows[i];
                // One after another from the top: each comes in a moment later and settles down into its place.
                float t = Anim.SineInOut(Math.Max(0, Math.Min(1, enter.Value * 1.7f - 0.7f * i / Math.Max(1, rows.Count - 1))));
                PaintRow(g, r, places[i], bg, t, p, (int)Math.Round(-S(10) * (1 - t)));
            }
        }

        void PaintRow(Graphics g, MenuRow r, Rectangle at, Color bg, float t, Palette p, int dy)
        {
            at.Y += dy;
            if (r.Line)
            {
                using (var pen = new Pen(Anim.Blend(bg, p.Border, t))) g.DrawLine(pen, at.X + S(8), at.Y + at.Height / 2, at.Right - S(8), at.Y + at.Height / 2);
                return;
            }
            int first = parts.FindIndex(x => x.Row == r);
            int head = r.Below ? at.Height / 2 : at.Height;
            Color row = bg;
            float h = r.Options == null ? TweenOf(KeyOf(parts[first])).Value : 0;
            if (h > 0.01f) { row = Anim.Blend(bg, p.Hover, h); Theme.FillRound(g, row, new RectangleF(at.X, at.Y + 1, at.Width, at.Height - 2), S(8)); }
            if (r.Options == null && first == focus && Focused) DrawFocus(g, new RectangleF(at.X, at.Y + 1, at.Width, at.Height - 2), S(8));
            bool on = r.On != null && r.On();
            Signs.Draw(g, r.Glyph, new PointF(at.X + S(20), at.Y + head / 2f), S(Signs.InText), Anim.Blend(row, Anim.Blend(p.TextDim, p.Accent, Math.Max(h, on ? 0.9f : 0)), t));
            TextDraw.DrawText(g, r.Text, Font, new Rectangle(at.X + S(40), at.Y, at.Width - S(44), head), Anim.Blend(row, p.Text, t), TextLeft);
            if (r.On != null) PaintSwitch(g, new RectangleF(at.Right - S(48), at.Y + (at.Height - S(20)) / 2f, S(36), S(20)), on, r.Key, row, t, h, p);
            else if (r.Options == null)
            {
                float cx = at.Right - S(16), cy = at.Y + at.Height / 2f, k = S(4);
                using (var pen = new Pen(Anim.Blend(row, Anim.Blend(p.TextDim, p.Accent, h), t), Math.Max(1.4f, S(2) * 0.75f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                    g.DrawLines(pen, new[] { new PointF(cx - k / 2, cy - k), new PointF(cx + k / 2, cy), new PointF(cx - k / 2, cy + k) });
            }
            if (r.Options == null) return;
            var mine = parts.Where(x => x.Row == r).ToList();
            var all = Rectangle.Union(mine[0].R, mine[mine.Count - 1].R);
            all.Offset(0, dy);
            Color track = Anim.Blend(bg, p.IsDark ? p.Bg : p.SurfaceAlt, t * (p.IsDark ? 0.75f : 1));
            Theme.FillRound(g, track, all, S(8));
            int picked = Math.Max(0, Math.Min(mine.Count - 1, r.Picked()));
            var pos = TweenOf(r.Key + "|at", picked);
            if (pos.Goal != picked) pos.To(picked, 200);
            // The mark slides and takes the width of what it goes to.
            int a = Math.Max(0, Math.Min(mine.Count - 1, (int)Math.Floor(pos.Value))), b = Math.Min(mine.Count - 1, a + 1);
            float f = pos.Value - a, mx = Anim.Lerp(mine[a].R.X, mine[b].R.X, f), mw = Anim.Lerp(mine[a].R.Width, mine[b].R.Width, f);
            Theme.FillRound(g, Anim.Blend(track, p.Accent, t * (p.IsDark ? 0.85f : 1)), new RectangleF(mx + S(2), all.Y + S(2), mw - S(4), all.Height - S(4)), S(6));
            for (int i = 0; i < mine.Count; i++)
            {
                float near = Math.Max(0, 1 - Math.Abs(pos.Value - i)), hv = TweenOf(KeyOf(mine[i])).Value;
                var o = mine[i].R;
                o.Offset(0, dy);
                if (parts.IndexOf(mine[i]) == focus && Focused) DrawFocus(g, o, S(7));
                TextDraw.DrawText(g, r.Options[i], Font, o, Anim.Blend(track, Anim.Blend(Anim.Blend(p.TextDim, p.Text, hv), p.AccentText, near), t), TextCenter);
            }
        }

        void PaintSwitch(Graphics g, RectangleF r, bool on, string key, Color bg, float t, float h, Palette p)
        {
            var knob = TweenOf(key + "|on", on ? 1 : 0);
            if (knob.Goal != (on ? 1 : 0)) knob.To(on ? 1 : 0, 180);
            float k = knob.Value;
            Theme.FillRound(g, Anim.Blend(bg, Anim.Blend(p.IsDark ? p.Bg : p.SurfaceAlt, p.Accent, k), t), r, r.Height / 2);
            Theme.DrawRound(g, Anim.Blend(bg, Anim.Blend(Anim.Blend(p.Border, p.TextDim, h * 0.4f), p.Accent, k), t), r, r.Height / 2);
            float d = r.Height - S(8);
            using (var b = new SolidBrush(Anim.Blend(bg, Anim.Blend(p.TextDim, Color.White, k), t))) g.FillEllipse(b, Anim.Lerp(r.X + S(4), r.Right - S(4) - d, k), r.Y + S(4), d, d);
        }
    }
}
