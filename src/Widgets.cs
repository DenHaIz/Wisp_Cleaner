using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace Wisp
{
    /// <summary>Rounded surface panel (10 px corners, no frame); children sit on the Surface color.</summary>
    class Card : BufferedPanel, IScalable
    {
        public string Title = "";
        /// <summary>Title strip height in design pixels.</summary>
        public int TitleBase;
        public int TitleHeight { get { return Theme.S(TitleBase); } }

        public void ApplyScale()
        {
            Padding = new Padding(Theme.S(1));
            Invalidate();
        }

        public Card()
        {
            Padding = new Padding(Theme.S(1));
            // The rounded corners depend on the size: a partial repaint left old ones behind.
            SetStyle(ControlStyles.ResizeRedraw, true);
        }

        public void ApplyTheme()
        {
            BackColor = Theme.Current.Surface;
            Invalidate(true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            var g = e.Graphics;
            // The body covers everything but the corners: only those get the parent's colour.
            int c = Theme.S(10) + 1;
            using (var b = new SolidBrush(Parent != null ? Parent.BackColor : p.Bg))
            {
                g.FillRectangle(b, 0, 0, c, c);
                g.FillRectangle(b, Width - c, 0, c, c);
                g.FillRectangle(b, 0, Height - c, c, c);
                g.FillRectangle(b, Width - c, Height - c, c, c);
            }
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
            Theme.FillRoundFast(g, p.Surface, r, Theme.S(10));
            if (Title.Length > 0 && TitleHeight > 0)
                TextDraw.DrawText(g, Title, Theme.HeadFont, new Rectangle(Theme.S(18), 0, Width - Theme.S(36), TitleHeight), p.Text,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        }
    }

    /// <summary>A line of text that fades in whenever it changes (footer status, hints).</summary>
    class StatusText : SkinControl, ISettles
    {
        readonly FlowText flow;
        public Color? ForeOverride;
        public TextFormatFlags Flags = TextLeft;

        public StatusText() { flow = new FlowText(Invalidate); }

        /// <summary>Changes the text: other words fade over, numbers flow into the new ones.</summary>
        public void SetText(string text)
        {
            text = text ?? "";
            if (text == Text) return;
            Text = text;
            flow.Set(text, IsHandleCreated && Visible);
        }

        public void Settle() { flow.Settle(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Color pb = ParentBg;
            e.Graphics.Clear(pb);
            flow.Draw(e.Graphics, Font, ClientRectangle, ForeOverride ?? Theme.Current.TextDim, pb, Flags);
        }
    }

    /// <summary>
    /// The footer's line: what runs now. It must inform without drawing the eye, so what stays the same in it stays
    /// still ("Downloading 2 of 5 ·"), numbers flow into the new ones, and only the rest fades over into the new words, slowly and
    /// not more often than once in a while; steps that pass quicker are never shown.
    /// </summary>
    class StatusLine : SkinControl
    {
        /// <summary>Other words come no sooner than this after the last ones (ms).</summary>
        const int Rest = 1500;

        readonly Tweened turn;
        string old = "", pending;
        double changedAt = -1e9;
        bool waiting;

        readonly FlowText flow;

        public StatusLine() { turn = new Tweened(Invalidate, 1f); flow = new FlowText(Invalidate); }

        /// <summary>at once: another page's line, not another step of the same work.</summary>
        public void SetText(string text, bool atOnce = false)
        {
            text = text ?? "";
            pending = null;
            if (text == Text) return;
            if (Anim.OnlyNumbersDiffer(text, Text)) { Text = text; flow.Set(text, turn.Value >= 1 && IsHandleCreated && Visible); return; }
            double wait = atOnce && turn.Value >= 1 ? 0 : Math.Max(changedAt + (atOnce ? 0 : Rest) - Anim.Now, turn.Value < 1 ? 60 : 0);
            if (wait > 0)
            {
                pending = text;
                if (waiting) return;
                waiting = true;
                Anim.Delay((int)wait + 1, () =>
                {
                    waiting = false;
                    if (pending != null && !IsDisposed) SetText(pending, atOnce);
                });
                return;
            }
            old = Text;
            Text = text;
            flow.Set(text, false);
            changedAt = Anim.Now;
            turn.Set(0);
            turn.To(1, old.Length == 0 ? 360 : 620);
        }

        /// <summary>How many characters at the start are the same words in both (numbers may differ).</summary>
        static int Same(string a, string b, out int inB)
        {
            string[] x = a.Split(' '), y = b.Split(' ');
            int n = 0, la = 0;
            inB = 0;
            while (n < x.Length - 1 && n < y.Length - 1 && (x[n] == y[n] || Anim.OnlyNumbersDiffer(x[n], y[n]))) { la += x[n].Length + 1; inB += y[n].Length + 1; n++; }
            return la;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Color bg = ParentBg, fg = Theme.Current.TextDim;
            g.Clear(bg);
            float t = turn.Value;
            if (t >= 1) { flow.Draw(g, Font, ClientRectangle, fg, bg, TextLeft); return; }
            int inNew, inOld = Same(old, Text, out inNew);
            string head = Text.Substring(0, inNew);
            int at = head.Length == 0 ? 0 : MeasureWidth(head + "|", Font) - MeasureWidth("|", Font);
            if (at > Width - Theme.S(60)) { at = 0; inNew = inOld = 0; head = ""; }
            if (head.Length > 0) TextDraw.DrawText(g, head, Font, new Rectangle(0, 0, at + Theme.S(4), Height), fg, TextLeft & ~TextFormatFlags.EndEllipsis);
            var rest = new Rectangle(at, 0, Width - at, Height);
            // The old goes in the first third, the new takes its time.
            if (t < 0.36f) TextDraw.DrawText(g, old.Substring(inOld), Font, rest, Anim.Blend(fg, bg, Anim.SineInOut(t / 0.36f)), TextLeft);
            else TextDraw.DrawText(g, Text.Substring(inNew), Font, rest, Anim.Blend(bg, fg, Anim.SineInOut((t - 0.36f) / 0.64f)), TextLeft);
        }
    }

    /// <summary>Animated check box drawing shared by the category list and the lists.</summary>
    static class CheckMark
    {
        /// <summary>value 0..1 = how checked (animates the tick being drawn); partial = some children checked.</summary>
        public static void Draw(Graphics g, RectangleF r, float value, bool partial, float hover, bool enabled, Color bg)
        {
            var p = Theme.Current;
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float on = partial ? 1f : value;
            Color border = Anim.Blend(Anim.Blend(Anim.Blend(p.Border, p.TextDim, 0.45f), p.TextDim, hover), p.Accent, on);
            Color fill = Anim.Blend(Anim.Blend(p.Surface, p.Hover, hover * 0.5f), p.Accent, on);
            if (!enabled)
            {
                border = Anim.Blend(border, bg, 0.55f);
                fill = Anim.Blend(fill, bg, 0.55f);
            }
            Theme.FillRound(g, fill, r, Theme.S(4));
            Theme.DrawRound(g, border, r, Theme.S(4));
            using (var pen = new Pen(enabled ? Color.White : Anim.Blend(Color.White, bg, 0.4f), Math.Max(1.6f, r.Width * 0.13f))
                   { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                if (partial)
                {
                    float y = r.Y + r.Height / 2;
                    g.DrawLine(pen, r.X + r.Width * 0.28f, y, r.Right - r.Width * 0.28f, y);
                }
                else if (value > 0.01f)
                {
                    // The tick is drawn on as the box fills: first stroke, then the long one.
                    var a = new PointF(r.X + r.Width * 0.24f, r.Y + r.Height * 0.53f);
                    var b = new PointF(r.X + r.Width * 0.43f, r.Y + r.Height * 0.71f);
                    var c = new PointF(r.X + r.Width * 0.77f, r.Y + r.Height * 0.32f);
                    float t1 = Math.Min(1, value / 0.4f), t2 = Math.Max(0, (value - 0.4f) / 0.6f);
                    var b1 = new PointF(Anim.Lerp(a.X, b.X, t1), Anim.Lerp(a.Y, b.Y, t1));
                    if (t2 <= 0) g.DrawLine(pen, a, b1);
                    else g.DrawLines(pen, new[] { a, b, new PointF(Anim.Lerp(b.X, c.X, t2), Anim.Lerp(b.Y, c.Y, t2)) });
                }
            }
            g.SmoothingMode = old;
        }
    }

    /// <summary>
    /// Placeholder bars with a soft light band sweeping across them, shown where a list is still
    /// loading. All placeholders share one clock, so bands on the same screen move in step.
    /// </summary>
    static class Shimmer
    {

        const int Period = 1500;

        public static Brush Make(int width, Color bg)
        {
            var p = Theme.Current;
            Color bar = Anim.Blend(bg, p.Pressed, p.IsDark ? 0.5f : 0.55f);
            Color hi = Anim.Blend(bar, p.IsDark ? p.TextDim : Color.White, p.IsDark ? 0.16f : 0.75f);
            float w = Math.Max(1, width);
            float band = Math.Max(Theme.S(140), w * 0.3f);
            float left = -2 * band, span = w + 4 * band;
            float phase = Anim.EaseInOut((float)(Anim.FrameNow % Period) / Period);
            float c = -band + phase * (w + 2 * band);
            var brush = new LinearGradientBrush(new RectangleF(left, 0, span, 1), bar, bar, 0f);
            brush.InterpolationColors = new ColorBlend
            {
                Colors = new[] { bar, bar, hi, bar, bar },
                Positions = new[] { 0f, (c - band / 2 - left) / span, (c - left) / span, (c + band / 2 - left) / span, 1f },
            };
            return brush;
        }

        public static void Bar(Graphics g, Brush b, RectangleF r)
        {
            using (var path = Theme.RoundRect(r, Math.Min(r.Height, r.Width) / 2))
                g.FillPath(b, path);
        }

        public static void Tile(Graphics g, Brush b, RectangleF r, float radius)
        {
            using (var path = Theme.RoundRect(r, radius))
                g.FillPath(b, path);
        }

        /// <summary>A stable pseudo-random 0..1 per (row, column), so placeholder bars vary in length.</summary>
        public static float Vary(int row, int col)
        {
            unchecked
            {
                uint h = (uint)(row * 73856093) ^ (uint)(col * 19349663 + 7);
                h ^= h >> 13;
                h *= 0x5bd1e995;
                h ^= h >> 15;
                return (h % 1000) / 1000f;
            }
        }

        /// <summary>Repaints the control every frame while loading() holds.</summary>
        public static void Run(Control c, object key, Func<bool> loading)
        {
            Anim.Frame(key, () =>
            {
                if (c.IsDisposed || !loading()) return false;
                if (Anim.Shown(c)) c.Invalidate();
                return true;
            });
        }
    }

    // ---------------------------------------------------------------------------------------------

    class CatItem
    {
        public object Tag;
        public Func<string> Name, Note;
        public long Size = -1;        // -1 = not measured yet
        public bool Checked, Warn;
        /// <summary>Cannot be ticked now (its program runs, the browser keeps it elsewhere); DisabledText says why in place of the note.</summary>
        public bool Disabled;
        public Func<string> DisabledText;
        /// <summary>
        /// A link row instead of a check row: no check box, an "open" mark; a click calls this
        /// (e.g. a newer driver on the vendor's site). Link rows never count as ticked.
        /// </summary>
        public Action Open;
        /// <summary>Shown in the size column instead of a size (link rows: the vendor).</summary>
        public string Badge;
        /// <summary>
        /// Link rows: the badge becomes a button that calls this (e.g. "download"); the rest
        /// of the row still calls Open.
        /// </summary>
        public Action Act;
        /// <summary>The button's caption while the mouse is over it (e.g. "cancel" on a running download); null: Badge.</summary>
        public string HoverBadge;
        /// <summary>The button is at least as wide as this text: a caption whose numbers change keeps its size.</summary>
        public string BadgeTemplate;
        /// <summary>
        /// A link row that can also be ticked (several drivers downloaded at once): its check box ticks it,
        /// the rest of the row still calls Open. Counted with the group's check box, like a check row.
        /// </summary>
        public bool Pick;

        /// <summary>Has a check box (a check row, or a link row that can be ticked).</summary>
        public bool Tickable { get { return !Disabled && (Open == null || Pick); } }
        /// <summary>What is written beside its name.</summary>
        public string NoteNow { get { return (Disabled && DisabledText != null ? DisabledText() : Note != null ? Note() : "") ?? ""; } }
    }

    class CatGroup
    {
        public object Tag;
        public Func<string> Name, Desc;
        public string Glyph = "";
        public bool Expanded;
        public readonly List<CatItem> Items = new List<CatItem>();

        public long CheckedSize
        {
            get
            {
                long s = 0;
                foreach (var i in Items) if (i.Checked && i.Tickable && i.Size > 0) s += i.Size;
                return s;
            }
        }

        /// <summary>Everything found in it, ticked or not (link rows: not the program's to remove).</summary>
        public long TotalSize { get { return Items.Where(i => i.Size > 0 && i.Open == null).Sum(i => i.Size); } }

        public bool Measured
        {
            get
            {
                foreach (var i in Items) if (i.Size < 0 && !i.Disabled && i.Open == null) return false;
                return true;
            }
        }
    }

    /// <summary>
    /// Expandable list of groups with check boxes and sizes (the "what to clean" list). Custom
    /// painted: expanding, checking, hovering, sizes arriving and scrolling are all animated.
    /// </summary>
    class CategoryList : SkinControl, IAccessParts
    {
        public readonly List<CatGroup> Groups = new List<CatGroup>();
        public event EventHandler CheckedChanged;

        readonly Dictionary<object, float> hover = new Dictionary<object, float>();
        readonly Dictionary<object, float> check = new Dictionary<object, float>();
        readonly Dictionary<object, float> expand = new Dictionary<object, float>();
        /// <summary>The sizes at the right: a new one flows out of the old one.</summary>
        readonly Dictionary<object, FlowText> sizes = new Dictionary<object, FlowText>();
        object hoverObj;
        float scroll, scrollTarget;
        readonly object scrollKey = new object();
        readonly Tweened barHover;
        bool dragging;
        int dragStartY;
        float dragStartScroll;

        /// <summary>How much air the rows have: 1 all of it, 0 the least (<see cref="Fit"/>).</summary>
        readonly Tweened air;
        int Air(int normal, int least) { return S(least) + (int)Math.Round((S(normal) - S(least)) * air.Value); }

        int GroupH { get { return Air(58, 50); } }
        /// <summary>A narrow list: a row's note goes under its name instead of being cut beside it.</summary>
        bool Stacked { get { return Width < Math.Max(S(620), Math.Min(S(900), widest)); } }
        /// <summary>What the longest row takes with its note beside its name.</summary>
        int widest;

        void MeasureRows()
        {
            widest = 0;
            foreach (var i in Groups.SelectMany(g => g.Items))
            {
                string note = i.NoteNow;
                if (note.Length == 0) continue;
                int end = i.Act != null ? (int)(Width - ActRect(i, 0, Width).X) + S(8) : MeasureWidth(i.Badge ?? SizeText(i.Size), Font) + S(44);
                widest = Math.Max(widest, S(82) + MeasureWidth(i.Name(), Font) + S(10) + (i.Pick && i.Open != null ? S(22) : 0) + (i.Warn ? S(15) : 0) +
                    MeasureWidth(note, Theme.SmallFont) + S(24) + end);
            }
        }

        protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); MeasureRows(); }

        int ItemH { get { return Stacked ? Air(50, 44) : Air(38, 32); } }

        /// <summary>A list only a little longer than its place gives up some air, and needs no scrolling. (Groups count as they will stand.)</summary>
        void Fit(bool glide)
        {
            int open = Groups.Where(g => g.Expanded).Sum(g => g.Items.Count);
            float all = Groups.Count * S(58) + open * S(Stacked ? 50 : 38) + S(4), least = Groups.Count * S(50) + open * S(Stacked ? 44 : 32) + S(4), to = 1;
            if (Groups.Count > 0 && Height > S(80) && all > Height && least <= Height) to = Math.Max(0, (Height - least) / Math.Max(1, all - least) - 0.05f);
            if (glide) air.To(to, 320); else air.Set(to);
        }

        bool loading;
        readonly object shimmerKey = new object();
        /// <summary>Shown when there are no groups and the list is not loading.</summary>
        public string EmptyText = "";
        /// <summary>Optional glyph drawn large above EmptyText, both centred (the "all done" look).</summary>
        public string EmptyGlyph = "";
        /// <summary>While true, clicks do not change the ticks (an operation is running on them).</summary>
        public bool Locked;

        /// <summary>While true and empty, placeholder rows shimmer in place of the groups.</summary>
        public bool Loading
        {
            get { return loading; }
            set
            {
                if (loading == value) return;
                loading = value;
                if (value) Shimmer.Run(this, shimmerKey, () => loading && Groups.Count == 0);
                Invalidate();
            }
        }

        public CategoryList()
        {
            barHover = new Tweened(Invalidate);
            air = new Tweened(() => { ClampScroll(); Invalidate(); }, 1f);
            Cursor = Cursors.Hand;
            UseKeyboard();
        }

        // ---------- keyboard and screen readers ----------

        /// <summary>The group or item the keyboard is on.</summary>
        object keyObj;

        /// <summary>Everything the arrows reach: groups and the items of open ones.</summary>
        List<object> Reachable()
        {
            var all = new List<object>();
            foreach (var g in Groups)
            {
                all.Add(g);
                if (g.Expanded) foreach (var i in g.Items) all.Add(i);
            }
            return all;
        }

        /// <summary>Where a group or an item is in the whole list (not scrolled).</summary>
        RectangleF Place(object o)
        {
            float y = 0;
            foreach (var g in Groups)
            {
                if (g == o) return new RectangleF(0, y, Width - S(10), GroupH);
                y += GroupH;
                float ex = Get(expand, g);
                int idx = g.Items.IndexOf(o as CatItem);
                if (idx >= 0) return new RectangleF(0, y + idx * ItemH, Width - S(10), ItemH);
                y += g.Items.Count * ItemH * ex;
            }
            return RectangleF.Empty;
        }

        protected override bool IsInputKey(Keys key)
        {
            return key == Keys.Up || key == Keys.Down || key == Keys.Left || key == Keys.Right || base.IsInputKey(key);
        }

        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            if (keyObj == null || !Reachable().Contains(keyObj)) keyObj = Groups.Count > 0 ? Groups[0] : null;
        }

        /// <summary>Arrows move; Right and Left open and close a group; Space ticks (or opens a link); Enter opens a group or a link, or presses the row's button.</summary>
        protected override void OnKeyDown(KeyEventArgs e)
        {
            var all = Reachable();
            if (all.Count == 0 || e.Modifiers != Keys.None) { base.OnKeyDown(e); return; }
            if (!all.Contains(keyObj))
            {
                // The list has changed under the keyboard: the first key only shows where it is now.
                keyObj = all[0];
                e.Handled = e.SuppressKeyPress = true;
                Invalidate();
                return;
            }
            int at = all.IndexOf(keyObj), to = -1;
            var g = all[at] as CatGroup;
            var item = all[at] as CatItem;
            switch (e.KeyCode)
            {
                case Keys.Down: to = at + 1; break;
                case Keys.Up: to = at - 1; break;
                case Keys.PageDown: to = at + 6; break;
                case Keys.PageUp: to = at - 6; break;
                case Keys.Home: to = 0; break;
                case Keys.End: to = all.Count - 1; break;
                case Keys.Right: if (g != null && !g.Expanded) Act(Part.GroupBody, g, false); break;
                case Keys.Left:
                    if (item != null) to = all.IndexOf(Groups.Find(x => x.Items.Contains(item)));
                    else if (g.Expanded) Act(Part.GroupBody, g, false);
                    break;
                case Keys.Space: if (!KeyRepeats) Act(g != null ? Part.GroupCheck : Part.Item, all[at], item != null && item.Pick); break;
                case Keys.Enter: if (!KeyRepeats) Act(g != null ? Part.GroupBody : item.Act != null ? Part.Act : Part.Item, all[at], false); break;
                default: base.OnKeyDown(e); return;
            }
            e.Handled = e.SuppressKeyPress = true;
            if (to != -1 || !Reachable().Contains(keyObj))
            {
                keyObj = all[Math.Max(0, Math.Min(all.Count - 1, to == -1 ? at : to))];
                var r = Place(keyObj);
                if (r.Top < scrollTarget) ScrollTo(r.Top);
                else if (r.Bottom > scrollTarget + Height) ScrollTo(r.Bottom - Height);
                AccessibilityNotifyClients(AccessibleEvents.Focus, all.IndexOf(keyObj));
            }
            Invalidate();
        }

        public override AccessibleRole AccessRole { get { return AccessibleRole.Outline; } }
        public override string AccessName { get { return Groups.Count == 0 ? EmptyText : ""; } }
        public int PartCount { get { return Reachable().Count; } }
        public int PartFocused { get { return Reachable().IndexOf(keyObj); } }
        public AccessibleRole PartRole(int i)
        {
            var item = Reachable()[i] as CatItem;
            return item == null ? AccessibleRole.OutlineItem : item.Tickable || item.Disabled ? AccessibleRole.CheckButton : AccessibleRole.Link;
        }

        public string PartName(int i)
        {
            object o = Reachable()[i];
            var g = o as CatGroup;
            if (g != null) return g.Name() + ", " + g.Desc();
            var item = (CatItem)o;
            string note = item.NoteNow;
            return item.Name() + (string.IsNullOrEmpty(note) ? "" : ", " + note) + (string.IsNullOrEmpty(item.Badge) ? "" : ", " + item.Badge);
        }

        public Rectangle PartRect(int i)
        {
            var r = Place(Reachable()[i]);
            r.Y -= scroll;
            return r.Bottom <= 0 || r.Top >= Height ? Rectangle.Empty : Rectangle.Round(r);
        }

        public AccessibleStates PartState(int i)
        {
            object o = Reachable()[i];
            var g = o as CatGroup;
            if (g != null) return g.Expanded ? AccessibleStates.Expanded : AccessibleStates.Collapsed;
            var it = (CatItem)o;
            return it.Disabled ? AccessibleStates.Unavailable : it.Checked ? AccessibleStates.Checked : AccessibleStates.None;
        }

        public void PartDo(int i)
        {
            object o = Reachable()[i];
            var item = o as CatItem;
            Act(item == null ? Part.GroupBody : Part.Item, o, item != null && item.Pick);
        }

        public void SetGroups(IEnumerable<CatGroup> groups)
        {
            Groups.Clear();
            Groups.AddRange(groups);
            MeasureRows();
            hover.Clear();
            check.Clear();
            expand.Clear();
            sizes.Clear();
            hoverObj = null;
            hoverAct = null;
            keyObj = null;
            foreach (var g in Groups)
            {
                expand[g] = g.Expanded ? 1 : 0;
                foreach (var i in g.Items) check[i] = i.Checked ? 1 : 0;
            }
            scroll = scrollTarget = 0;
            loading = false;
            Fit(false);
            Invalidate();
        }

        /// <summary>Call after an item's Size changed: the new size flows in.</summary>
        public void SizeArrived(CatItem item)
        {
            InvalidateRow(item);
            InvalidateRow(Groups.Find(g => g.Items.Contains(item)));
        }

        void DrawSize(Graphics g, object row, string text, Font f, RectangleF r, Color c, Color back)
        {
            FlowText t;
            if (!sizes.TryGetValue(row, out t))
            {
                sizes[row] = t = new FlowText(() => InvalidateRow(row));
                t.Set(text, false);
            }
            else t.Set(text, IsHandleCreated && Visible);
            t.Draw(g, f, Rectangle.Round(r), c, back, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }

        public void RefreshChecks()
        {
            foreach (var g in Groups)
                foreach (var i in g.Items) AnimateCheck(i);
        }

        void AnimateCheck(CatItem i)
        {
            float from;
            if (!check.TryGetValue(i, out from)) from = 0;
            float to = i.Checked ? 1 : 0;
            var it = i;
            Anim.Run(Tuple.Create(this, (object)it, "c"), to > from ? 260 : 160, t => { check[it] = from + (to - from) * t; Invalidate(); });
        }

        void Animate(Dictionary<object, float> map, object key, string tag, float to, int ms, Func<float, float> ease = null)
        {
            float from;
            if (!map.TryGetValue(key, out from)) from = 0;
            // Hover changes one row: only that row is painted again.
            object row = tag == "h" ? key : (tag == "ha" ? ((Tuple<object, string>)key).Item1 : null);
            Anim.Run(Tuple.Create(this, key, tag), ms, t =>
            {
                map[key] = from + (to - from) * t;
                if (row != null) InvalidateRow(row);
                else
                {
                    ClampScroll();
                    Invalidate();
                }
            }, null, ease);
        }

        /// <summary>Repaints the row of a group or an item where it is drawn now (everything when it is not found).</summary>
        void InvalidateRow(object o)
        {
            float y = -(float)Math.Round(scroll);
            foreach (var g in Groups)
            {
                if (g == o) { Invalidate(new Rectangle(0, (int)y - 1, Width, GroupH + 2)); return; }
                y += GroupH;
                float ex = Get(expand, g);
                int idx = g.Items.IndexOf(o as CatItem);
                if (idx >= 0)
                {
                    Invalidate(new Rectangle(0, (int)(y + idx * ItemH - (1 - ex) * S(10)) - 1, Width, ItemH + 2));
                    return;
                }
                y += (float)Math.Round(g.Items.Count * ItemH * ex);
            }
            Invalidate();
        }

        float Get(Dictionary<object, float> map, object key)
        {
            float v;
            return map.TryGetValue(key, out v) ? v : 0;
        }

        float ContentHeight
        {
            get
            {
                float h = 0;
                foreach (var g in Groups) h += GroupH + g.Items.Count * ItemH * Get(expand, g);
                return h + S(4);
            }
        }

        float MaxScroll { get { return Math.Max(0, ContentHeight - Height); } }

        protected override void OnResize(EventArgs e) { base.OnResize(e); Fit(false); ClampScroll(); }

        void ClampScroll()
        {
            float max = MaxScroll;
            if (scrollTarget > max) scrollTarget = max;
            if (scroll > max) scroll = max;
        }

        void ScrollTo(float target)
        {
            scrollTarget = Math.Max(0, Math.Min(MaxScroll, target));
            if (Math.Abs(scrollTarget - scroll) < 0.5f) return;
            // Rows slide away from under a resting pointer: none is lit on the way, the one it ends on is.
            SetHover(null);
            SetHoverAct(null);
            Anim.Follow(scrollKey, () => scroll, v =>
            {
                scroll = v;
                Invalidate();
                if (Math.Abs(v - scrollTarget) < 0.01f) HoverAgain();
            }, () => scrollTarget);
        }

        /// <summary>The rows moved, not the pointer: lights what is under it now.</summary>
        void HoverAgain()
        {
            if (!pointerIn || dragging || !IsHandleCreated || !Visible) return;
            var pt = PointToClient(Cursor.Position);
            object o = null;
            var part = ClientRectangle.Contains(pt) && pt.X < Width - S(12) ? HitTest(pt, out o) : Part.None;
            var under = o as CatItem;
            if (under != null && under.Disabled) o = null;
            SetHover(o);
            SetHoverAct(part == Part.Act ? o : null);
        }

        bool pointerIn;

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            ScrollTo(scrollTarget - e.Delta / 120f * ItemH * 2.5f);
        }

        // ---------- hit testing ----------

        enum Part { None, GroupCheck, GroupBody, Item, Act }

        Part HitTest(Point pt, out object obj)
        {
            obj = null;
            float y = -scroll;
            foreach (var g in Groups)
            {
                if (pt.Y >= y && pt.Y < y + GroupH)
                {
                    obj = g;
                    return pt.X < S(48) ? Part.GroupCheck : Part.GroupBody;
                }
                y += GroupH;
                float block = g.Items.Count * ItemH * Get(expand, g);
                if (pt.Y >= y && pt.Y < y + block)
                {
                    int idx = (int)((pt.Y - y) / ItemH);
                    if (idx >= 0 && idx < g.Items.Count)
                    {
                        var item = g.Items[idx];
                        obj = item;
                        if (item.Act != null && !item.Disabled && ActRect(item, y + idx * ItemH, Width - S(10)).Contains(pt)) return Part.Act;
                        return Part.Item;
                    }
                }
                y += block;
            }
            return Part.None;
        }

        /// <summary>The button of a row with an Act: its caption (Badge) in a pill at the right end of the row.</summary>
        RectangleF ActRect(CatItem item, float y, int w)
        {
            float bw = Math.Max(Math.Max(MeasureWidth(item.Badge ?? "", Font), item.HoverBadge != null ? MeasureWidth(item.HoverBadge, Font) : 0),
                                item.BadgeTemplate != null ? MeasureWidth(item.BadgeTemplate, Font) : 0) + S(24);
            return new RectangleF(w - S(32) - bw, y + (ItemH - S(26)) / 2, bw, S(26));
        }

        object hoverAct;

        void SetHoverAct(object item)
        {
            if (item == hoverAct) return;
            if (hoverAct != null) Animate(hover, Tuple.Create(hoverAct, "act"), "ha", 0, 220);
            if (item != null) Animate(hover, Tuple.Create(item, "act"), "ha", 1, 110);
            hoverAct = item;
        }

        Rectangle ThumbRect()
        {
            float content = ContentHeight;
            if (content <= Height + 1) return Rectangle.Empty;
            int h = Math.Max(S(32), (int)(Height * Height / content));
            int y = (int)((Height - h) * (scroll / Math.Max(1, content - Height)));
            return new Rectangle(Width - S(8), y, S(6), h);
        }

        void SetHover(object o)
        {
            if (o == hoverObj) return;
            if (hoverObj != null) Animate(hover, hoverObj, "h", 0, 220);
            if (o != null) Animate(hover, o, "h", 1, 110);
            hoverObj = o;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            pointerIn = true;
            if (dragging)
            {
                var tr = ThumbRect();
                float range = Height - tr.Height;
                if (range > 0)
                {
                    scroll = scrollTarget = Math.Max(0, Math.Min(MaxScroll, dragStartScroll + (e.Y - dragStartY) * MaxScroll / range));
                    Anim.Cancel(scrollKey);
                    Invalidate();
                }
                return;
            }
            bool onBar = ThumbRect().Width > 0 && e.X >= Width - S(12);
            barHover.To(onBar ? 1 : 0, onBar ? 120 : 260);
            object o = null;
            var part = onBar ? Part.None : HitTest(e.Location, out o);
            var under = o as CatItem;
            if (under != null && under.Disabled) o = null;
            SetHover(o);
            SetHoverAct(part == Part.Act ? o : null);
            Cursor = o != null ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            pointerIn = false;
            SetHover(null);
            SetHoverAct(null);
            if (!dragging) barHover.To(0, 260);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            var tr = ThumbRect();
            if (tr.Width > 0 && e.X >= Width - S(12))
            {
                if (tr.Contains(new Point(tr.X, e.Y)))
                {
                    dragging = true;
                    dragStartY = e.Y;
                    dragStartScroll = scroll;
                    Capture = true;
                }
                else ScrollTo(scrollTarget + (e.Y < tr.Y ? -Height : Height) * 0.9f);
                return;
            }
            object o;
            var part = HitTest(e.Location, out o);
            if (o != null) keyObj = o;
            if (CanSelect && !Focused) Focus();
            Act(part, o, e.X < S(78));
        }

        /// <summary>A click (or a key) on a part of the list; onCheck: on the check box of a row that can also be opened.</summary>
        void Act(Part part, object o, bool onCheck)
        {
            var g = o as CatGroup;
            var item = o as CatItem;
            if (item != null && item.Disabled) return;
            if (part == Part.Act && item != null)
            {
                item.Act();
                return;
            }
            // A link row that can be ticked: its check box ticks it, the rest of the row opens.
            if (part == Part.Item && item != null && item.Open != null && !(item.Pick && onCheck))
            {
                item.Open();
                return;
            }
            if (part == Part.GroupCheck && g != null && !g.Items.Exists(i => i.Tickable)) part = Part.GroupBody;
            if (Locked && (part == Part.GroupCheck || part == Part.Item)) return;
            if (part == Part.GroupCheck && g != null)
            {
                bool all = true;
                foreach (var i in g.Items) if (i.Tickable && !i.Checked) all = false;
                foreach (var i in g.Items) if (i.Tickable) { i.Checked = !all; AnimateCheck(i); }
                if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
            }
            else if (part == Part.GroupBody && g != null)
            {
                g.Expanded = !g.Expanded;
                Animate(expand, g, "e", g.Expanded ? 1 : 0, 320, Anim.EaseInOut);
                Fit(true);
                if (g.Expanded)
                {
                    // Bring the opened group into view once it has grown.
                    var grp = g;
                    Anim.Delay(330, () =>
                    {
                        float top = -scroll, y = 0;
                        foreach (var x in Groups) { if (x == grp) break; y += GroupH + x.Items.Count * ItemH * Get(expand, x); }
                        float bottom = y + GroupH + grp.Items.Count * ItemH;
                        if (bottom - scrollTarget > Height) ScrollTo(Math.Min(y, bottom - Height + S(8)));
                    });
                }
            }
            else if (part == Part.Item && item != null)
            {
                item.Checked = !item.Checked;
                AnimateCheck(item);
                if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (dragging)
            {
                dragging = false;
                Capture = false;
            }
        }

        /// <summary>A dialog came up in the middle of a drag: there will be no button-up.</summary>
        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!dragging || Capture) return;
            dragging = false;
            Invalidate();
        }

        // ---------- painting ----------

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            var g = e.Graphics;
            Color bg = ParentBg;
            g.Clear(bg);
            if (Groups.Count == 0)
            {
                if (loading) PaintSkeleton(g, bg);
                else if (EmptyGlyph.Length > 0)
                {
                    // The glyph with the text under it, both in the middle of the list.
                    int tile = S(48), top = (Height - tile - S(16) - S(40)) / 2;
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    Signs.Draw(g, EmptyGlyph, new PointF(Width / 2f, top + tile / 2f), S(Signs.Empty), p.TextDim);
                    TextDraw.DrawText(g, EmptyText, Font, new Rectangle(S(16), top + tile + S(16), Width - S(32), S(40)), p.TextDim,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                    g.SmoothingMode = SmoothingMode.None;
                }
                else if (EmptyText.Length > 0)
                    TextDraw.DrawText(g, EmptyText, Font, new Rectangle(0, S(24), Width, S(40)), p.TextDim, TextCenter);
                return;
            }
            // Whole pixels everywhere: text snaps to pixels, so shapes must too or rows shimmer while moving.
            float y = -(float)Math.Round(scroll);
            int w = Width - S(10);
            // Only what lies in the area being repainted (a hover repaints one row).
            var clip = e.ClipRectangle;
            for (int gi = 0; gi < Groups.Count; gi++)
            {
                var grp = Groups[gi];
                float ex = Get(expand, grp);
                float block = (float)Math.Round(grp.Items.Count * ItemH * ex);
                if (y + GroupH >= clip.Top && y < Math.Min(Height, clip.Bottom)) PaintGroup(g, grp, y, w, bg, ex);
                y += GroupH;
                if (block > 0.5f && y < Height && y + block > 0)
                {
                    var state = g.Save();
                    g.SetClip(new RectangleF(0, y, Width, block));
                    TextDraw.Clipped = ex < 1;
                    try
                    {
                        for (int i = 0; i < grp.Items.Count; i++)
                        {
                            float iy = (float)Math.Round(y + i * ItemH - (1 - ex) * S(10));
                            if (iy + ItemH < Math.Max(0, clip.Top) || iy > Math.Min(Height, clip.Bottom)) continue;
                            PaintItem(g, grp.Items[i], iy, w, bg, ex);
                        }
                    }
                    finally { TextDraw.Clipped = false; }
                    g.Restore(state);
                }
                y += block;
                if (gi < Groups.Count - 1)
                    using (var pen = new Pen(Anim.Blend(bg, p.Border, 0.6f))) g.DrawLine(pen, S(16), (int)y, w - S(6), (int)y);
            }

            var tr = ThumbRect();
            if (tr.Width > 0)
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float bh = barHover.Value;
                var r = new RectangleF(tr.X + (1 - bh) * S(2), tr.Y, tr.Width - (1 - bh) * S(2), tr.Height);
                Theme.FillRound(g, Anim.Blend(p.Border, p.TextDim, bh * 0.6f), r, r.Width / 2);
            }
        }

        void PaintSkeleton(Graphics g, Color bg)
        {
            var p = Theme.Current;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int w = Width - S(10);
            using (var b = Shimmer.Make(Width, bg))
            using (var pen = new Pen(Anim.Blend(bg, p.Border, 0.6f)))
            {
                int y = 0;
                for (int i = 0; y < Height; i++)
                {
                    float cy = y + GroupH / 2f;
                    Shimmer.Tile(g, b, new RectangleF(S(18), cy - S(9), S(18), S(18)), S(4));
                    float room = Math.Max(S(60), w - S(84) - S(170));
                    Shimmer.Bar(g, b, new RectangleF(S(48), y + S(14), room * (0.28f + 0.3f * Shimmer.Vary(i, 0)), S(12)));
                    Shimmer.Bar(g, b, new RectangleF(S(48), y + S(35), room * (0.45f + 0.4f * Shimmer.Vary(i, 1)), S(9)));
                    Shimmer.Bar(g, b, new RectangleF(w - S(40) - S(64), cy - S(6), S(64), S(12)));
                    y += GroupH;
                    if (y < Height) g.DrawLine(pen, S(16), y, w - S(6), y);
                }
            }
            g.SmoothingMode = SmoothingMode.None;
        }

        string SizeText(long size)
        {
            return size < 0 ? "…" : (size == 0 ? "0" : L.Size(size));
        }

        void PaintGroup(Graphics g, CatGroup grp, float y, int w, Color bg, float ex)
        {
            var p = Theme.Current;
            float h = Get(hover, grp);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (h > 0.01f)
                Theme.FillRound(g, Anim.Blend(bg, p.Hover, h * 0.55f), new RectangleF(S(6), y + S(4), w - S(6), GroupH - S(8)), S(6));
            Color rowBg = Anim.Blend(bg, p.Hover, h * 0.55f);
            if (grp == keyObj && FocusRing) DrawFocus(g, new RectangleF(S(6), y + S(4), w - S(6), GroupH - S(8)), S(6));

            // group check box: all / some / none of the enabled items
            int on = 0, total = 0;
            float sum = 0;
            bool links = false;
            foreach (var i in grp.Items)
            {
                if (i.Open != null) links = true;
                if (!i.Tickable) continue;
                total++;
                if (i.Checked) on++;
                sum += Get(check, i);
            }
            bool partial = on > 0 && on < total;
            float value = total > 0 ? sum / total : 0;
            bool linkGroup = links && total == 0 && !grp.Items.Exists(i => i.Disabled);
            if (linkGroup) value = 0.6f;
            else CheckMark.Draw(g, new RectangleF(S(18), y + (GroupH - S(18)) / 2f, S(18), S(18)), partial ? 1 : value, partial, h, total > 0, rowBg);

            // icon
            Signs.Draw(g, grp.Glyph, new PointF(S(60), y + GroupH / 2f), S(Signs.InTile), p.TextDim);

            bool measured = grp.Measured;
            // Download rows: a size only once something with a known size is ticked (vendors rarely tell it).
            bool picks = grp.Items.Exists(i => i.Pick);
            string size = linkGroup || (picks && grp.CheckedSize == 0) ? "" : (measured ? SizeText(on == 0 ? grp.TotalSize : grp.CheckedSize) : "…");   // (nothing ticked: what there is, in grey)
            int tx = S(84);
            int sizeW = size.Length == 0 ? 0 : Math.Max(MeasureWidth(size, Theme.UiBold), MeasureWidth("888,8\u00A0МБ", Theme.UiBold)) + S(12);
            float ty = y - (S(58) - GroupH) / 2f;   // (the two lines stay together in the middle)
            var titleR = new Rectangle(tx, (int)ty + S(10), w - tx - sizeW - S(40), S(20));
            TextDraw.DrawText(g, grp.Name(), Theme.UiBold, titleR, p.Text, TextLeft);
            TextDraw.DrawText(g, grp.Desc(), Theme.SmallFont, new RectangleF(tx, ty + S(30), titleR.Width, S(18)), p.TextDim, TextLeft);

            DrawSize(g, grp, size, Theme.UiBold, new RectangleF(w - sizeW - S(40), y, sizeW, GroupH), Anim.Blend(p.TextDim, p.Text, Math.Min(1, sum)), rowBg);

            // chevron rotates from "right" to "down" as the group opens
            var c = new PointF(w - S(18), y + GroupH / 2f);
            float k = S(4);
            double ang = (ex * 90 - 90) * Math.PI / 180;
            Func<float, float, PointF> rot = (dx, dy) => new PointF(
                c.X + (float)(dx * Math.Cos(ang) - dy * Math.Sin(ang)), c.Y + (float)(dx * Math.Sin(ang) + dy * Math.Cos(ang)));
            using (var pen = new Pen(Anim.Blend(p.TextDim, p.Text, h), Math.Max(1.4f, S(2) * 0.8f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                g.DrawLines(pen, new[] { rot(-k, -k / 2), rot(0, k / 2), rot(k, -k / 2) });
            g.SmoothingMode = SmoothingMode.None;
        }

        void PaintItem(Graphics g, CatItem item, float y, int w, Color bg, float ex)
        {
            var p = Theme.Current;
            float h = Get(hover, item);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (h > 0.01f)
                Theme.FillRound(g, Anim.Blend(bg, p.Hover, h * 0.5f), new RectangleF(S(40), y + S(3), w - S(40), ItemH - S(6)), S(6));
            Color rowBg = Anim.Blend(bg, p.Hover, h * 0.5f);
            if (item == keyObj && FocusRing) DrawFocus(g, new RectangleF(S(40), y + S(3), w - S(40), ItemH - S(6)), S(6));
            Color text = Anim.Blend(bg, item.Disabled ? p.TextDim : p.Text, ex);

            if (!item.Tickable && !item.Disabled)
                Signs.Draw(g, "@open", new PointF(S(60), y + ItemH / 2f), S(Signs.InText), Anim.Blend(bg, Anim.Blend(p.TextDim, p.Accent, 0.55f + 0.45f * h), ex));
            else
                CheckMark.Draw(g, new RectangleF(S(52), y + (ItemH - S(16)) / 2f, S(16), S(16)), item.Disabled ? 0 : Get(check, item), false, h, !item.Disabled, rowBg);
            int x = S(82);
            string name = item.Name();
            string size = item.Disabled ? "" : item.Badge ?? SizeText(item.Size);
            // (Room for the widest size: the words before it do not get cut anew when it arrives.)
            int sizeW = Math.Max(MeasureWidth(size, Font), size.Length > 0 ? MeasureWidth("888,8\u00A0МБ", Font) : 0) + S(4);
            RectangleF act = RectangleF.Empty;
            if (item.Act != null && !item.Disabled)
            {
                act = ActRect(item, y, w);
                sizeW = (int)(w - act.X) - S(40) + S(8);
            }
            int maxName = w - x - sizeW - S(52);
            string note = item.NoteNow;
            bool under = Stacked && note.Length > 0;
            float uy = y - (S(50) - ItemH) / 2f, ny = under ? uy + S(5) : y, nh = under ? S(20) : ItemH;
            if (under)
                TextDraw.DrawText(g, note, Theme.SmallFont, new RectangleF(x, uy + S(25), maxName, S(19)), Anim.Blend(bg, p.TextDim, ex), TextLeft);
            TextDraw.DrawText(g, name, Font, new RectangleF(x, ny, maxName, nh), text, TextLeft);
            x += Math.Min(maxName, MeasureWidth(name, Font)) + S(10);
            if (item.Pick && item.Open != null && x < w - sizeW - S(52))
            {
                // The rest of the row opens the driver's page: the link mark says so, brighter under the mouse.
                Signs.Draw(g, "@open", new PointF(x + S(6), ny + nh / 2f), S(Signs.Small), Anim.Blend(bg, Anim.Blend(p.TextDim, p.Accent, 0.4f + 0.6f * h), ex * (0.55f + 0.45f * h)));
                x += S(12) + S(10);
            }
            if (item.Warn)
            {
                int d = S(7);
                using (var b = new SolidBrush(Anim.Blend(bg, p.Amber, ex)))
                    g.FillEllipse(b, x, ny + (nh - d) / 2f, d, d);
                x += d + S(8);
            }
            if (!under && note.Length > 0 && x < w - sizeW - S(52))
                TextDraw.DrawText(g, note, Theme.SmallFont, new RectangleF(x, y, w - sizeW - S(52) - x, ItemH),
                    Anim.Blend(bg, p.TextDim, ex), TextLeft);

            if (!act.IsEmpty)
            {
                // The button: accent outline, filled more as the mouse comes over it.
                float ha = Get(hover, Tuple.Create((object)item, "act"));
                using (var path = Theme.RoundRect(act, act.Height / 2))
                {
                    using (var b = new SolidBrush(Anim.Blend(bg, Anim.Blend(rowBg, p.Accent, 0.10f + 0.22f * ha), ex)))
                        g.FillPath(b, path);
                    using (var pen = new Pen(Anim.Blend(bg, Anim.Blend(p.Border, p.Accent, 0.55f + 0.45f * ha), ex), Math.Max(1f, S(1))))
                        g.DrawPath(pen, path);
                }
                TextDraw.DrawText(g, (item.HoverBadge != null && ha > 0.5f ? item.HoverBadge : item.Badge) ?? "", Font, Rectangle.Round(act), Anim.Blend(bg, Anim.Blend(p.AccentInk, p.Text, ha * 0.5f), ex),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            }
            else
            {
                Color sc = Anim.Blend(p.TextDim, p.Text, 0.6f * Get(check, item));
                DrawSize(g, item, size, Font, new RectangleF(w - sizeW - S(40), y, sizeW, ItemH), Anim.Blend(bg, sc, ex), Anim.Blend(bg, rowBg, ex));
            }
            g.SmoothingMode = SmoothingMode.None;
        }
    }

    // ---------------------------------------------------------------------------------------------

    /// <summary>
    /// How much of the drive that is cleaned is free: a line of words and a thin scale under it. With more than one
    /// disk in the PC it is a button, too: it opens the list of them.
    /// </summary>
    class DriveLine : SkinControl, ISettles
    {
        readonly Tweened used, hover, press;
        readonly FlowText words;
        long free = -1, total;
        bool many;

        public DriveLine()
        {
            used = new Tweened(Invalidate);
            hover = new Tweened(Invalidate);
            press = new Tweened(Invalidate);
            words = new FlowText(Invalidate);
            UseKeyboard();
            TabStop = false;
        }

        public override string AccessName { get { return words.Text; } }
        public override AccessibleRole AccessRole { get { return many ? AccessibleRole.ButtonMenu : AccessibleRole.StaticText; } }

        /// <summary>There is a drive to choose.</summary>
        public bool Many { get { return many; } }

        /// <summary>Reads the drives again (root: "D:\\", or "" for all of them); the scale moves to the new share.</summary>
        public void Read(string root)
        {
            var all = Drives.All();
            many = all.Count > 1 || root.Length > 0 && !all.Exists(d => d.Root == root);
            TabStop = many;
            Cursor = many && Enabled ? Cursors.Hand : Cursors.Default;
            var mine = all.Where(d => root.Length == 0 || d.Root == root).ToList();
            total = mine.Sum(d => d.Total);
            free = mine.Count == 0 ? -1 : mine.Sum(d => d.Free);
            string text;
            if (mine.Count == 0) text = root.Length == 0 ? "" : string.Format(L.T("Диск {0} не подключён", "Drive {0} is not connected"), root.Substring(0, 1));
            else if (mine.Count == 1) text = string.Format(L.T("Диск {0}: свободно {1} из {2}", "Drive {0}: {1} free of {2}"), mine[0].Root.Substring(0, 1), L.Size(free), L.Size(total));
            else text = string.Format(L.T("Все диски ({0}): свободно {1} из {2}", "All drives ({0}): {1} free of {2}"), mine.Count > 3 ? mine.Count.ToString() : string.Join(", ", mine.Select(d => d.Root.Substring(0, 1))), L.Size(free), L.Size(total));
            bool shown = IsHandleCreated && Visible;
            words.Set(text, shown);
            float share = free < 0 || total <= 0 ? 0 : 1 - free / (float)total;
            if (shown) used.To(share, 700); else used.Set(share);
            Invalidate();
        }

        public void Settle() { words.Settle(); used.Set(used.Goal); }

        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            Cursor = many && Enabled ? Cursors.Hand : Cursors.Default;
            if (!Enabled) { hover.To(0, 160); press.Set(0); }
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); if (many) hover.To(1, 120); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover.To(0, 200); press.To(0, 120); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (many && e.Button == MouseButtons.Left) press.To(1, 70); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); press.To(0, 160); }
        public override void Press() { if (many) base.Press(); }

        /// <summary>The height of the line of words, and where it ends.</summary>
        public int LineHeight { get { return Height - S(6) - S(6); } }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            var g = e.Graphics;
            Color bg = ParentBg;
            g.Clear(bg);
            if (words.Text.Length == 0) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int bar = S(6), line = LineHeight, arrow = many ? S(18) : 0;
            float h = hover.Value;
            Color under = Anim.Blend(Anim.Blend(bg, p.Hover, h * 0.8f), p.Pressed, press.Value * 0.6f);
            if (many)
            {
                // As wide as its words: a button that says it is one by the arrow, and lights up under the mouse.
                float w = Math.Min(Width, words.Width(Font) + arrow + S(20));
                var pill = new RectangleF((Width - w) / 2, 0, w, line);
                if (h > 0.01f) Theme.FillRound(g, under, pill, S(6));
                if (FocusRing) DrawFocus(g, pill, S(6));
                float k = S(4), cx = pill.Right - S(10) - k, cy = line / 2f;
                using (var pen = new Pen(Anim.Blend(p.TextDim, p.Text, h), Math.Max(1.4f, S(2) * 0.8f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                    if (Enabled) g.DrawLines(pen, new[] { new PointF(cx - k, cy - k / 2), new PointF(cx, cy + k / 2), new PointF(cx + k, cy - k / 2) });
            }
            words.Draw(g, Font, new Rectangle(S(4), 0, Width - S(8) - arrow, line), Anim.Blend(p.TextDim, p.Text, many ? h : 0), under, TextCenter | TextFormatFlags.EndEllipsis);
            if (free < 0) return;
            var r = new RectangleF(0.5f, Height - bar - 1, Width - 1, bar);
            Theme.FillRound(g, Anim.Blend(bg, p.IsDark ? p.SurfaceAlt : p.Pressed, 0.9f), r, bar / 2f);
            // Nearly full: amber, then red.
            float share = 1 - free / (float)Math.Max(1, total);
            Color c = share > 0.95f ? p.Danger : share > 0.88f ? p.Amber : p.Accent;
            float full = Math.Max(bar, r.Width * Math.Max(0, Math.Min(1, used.Value)));
            Theme.FillRound(g, c, new RectangleF(r.X, r.Y, full, r.Height), bar / 2f);
        }
    }

    enum RingState { Scanning, Ready, Cleaning, Done }

    /// <summary>
    /// The big round "clean" button: the Wisp mark drawn large.
    /// <para>
    /// As in DriveUP, the ring is always one arc (where it starts and how long it is). A state only says
    /// where the arc should be; on a change the arc travels there from wherever it is drawn now, so nothing
    /// ever jumps: the spinning arc slows down and settles into the logo, the logo's gap opens into the
    /// cleaning progress, a full ring unwinds back into the spinner. Dust keeps flying off the arc's head
    /// (frozen in flight while idle), sparkles grow and shrink, the figures of the number flow into one another.
    /// </para>
    /// </summary>
    class CleanRing : SkinControl, IScalable, ISettles
    {
        public void ApplyScale()
        {
            if (numFont != null) numFont.Dispose();
            if (capFont != null) capFont.Dispose();
            numFont = capFont = null;
            FitFonts(RingSize);
            Invalidate();
        }

        RingState state = RingState.Scanning;
        bool introPending = true;

        // Arc travel: from the arc shown when the state changed to the new state's arc.
        float fromStart = Logo.SolidStart, fromSweep = 0, startOffset, travel = 1;
        Func<float, float> travelEase = Anim.EaseInOut;
        float lastStart = Logo.SolidStart, lastSweep;

        float progress, dust, sparkleReady, sparkleDone, phase;
        // (A float would lose the last megabytes of a large number.)
        double shownBytes, bytesTarget;
        double lastPhaseAt = -1;
        long targetBytes;
        // Cleaning: the progress shown follows the reported one frame by frame (restarting a tween on every
        // report, several a second, reset its speed each time and the arc moved in jerks). The number in the
        // middle does the same while frames run (scanning, cleaning): it counts at an even pace, not in surges.
        float progressTarget;
        bool followBytes;
        float lastStep = -1;
        // The arc's speed as drawn (deg/s), so a spinning arc that settles keeps its speed and brakes from it
        // (a plain ease started it at a speed of its own: it braked hard or sped up first).
        float startVel, sweepVel, velSec = -1, velStart, velSweep;
        bool hermite;
        float m0Start, m0Sweep;
        readonly RollingNumber number = new RollingNumber();
        readonly FlowText caption;
        readonly Tweened hover, press;
        readonly object frameKey = new object(), numKey = new object(), travelKey = new object(), progKey = new object(),
            dustKey = new object(), readyKey = new object(), doneKey = new object();
        bool running;
        bool clickable;
        Font numFont, capFont;

        /// <summary>The ring is a button (there is something to clean): hand cursor and hover.</summary>
        public bool Clickable
        {
            get { return clickable; }
            set
            {
                if (clickable == value) return;
                clickable = value;
                Cursor = value ? Cursors.Hand : Cursors.Default;
                if (!value && hover != null) hover.To(0, 200);
            }
        }

        /// <summary>Nearly the whole control: only what hovering and the last sparkles add is left around it.</summary>
        float RingSize { get { return (Math.Min(Width, Height) - S(16)) * 0.94f; } }
        // Display frame time, so the arc moves the same amount every refresh (not when the paint happens to run).
        double born = Anim.Now;
        float Sec { get { return (float)((Anim.FrameNow - born) / 1000); } }

        /// <summary>The ring grows with the window; its number and caption grow with it.</summary>
        void FitFonts(float ring)
        {
            float k = Math.Max(0.85f, Math.Min(2.6f, ring / S(276)));
            float numPt = (float)Math.Round(Theme.BigFont.SizeInPoints * 1.12f * k * 2) / 2;
            float capPt = (float)Math.Round(Theme.UiFont.SizeInPoints * Math.Max(1f, Math.Min(1.7f, 0.35f + k * 0.65f)) * 2) / 2;
            if (numFont == null || Math.Abs(numFont.SizeInPoints - numPt) > 0.01f)
            {
                if (numFont != null) numFont.Dispose();
                numFont = new Font(Theme.BigFont.FontFamily, numPt, Theme.BigFont.Style);
            }
            if (capFont == null || Math.Abs(capFont.SizeInPoints - capPt) > 0.01f)
            {
                if (capFont != null) capFont.Dispose();
                capFont = new Font(Theme.UiFont.FontFamily, capPt, Theme.UiFont.Style);
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            FitFonts(RingSize);
        }

        public CleanRing()
        {
            caption = new FlowText(Invalidate);
            hover = new Tweened(Invalidate);
            press = new Tweened(Invalidate);
        }

        public RingState State { get { return state; } }

        /// <summary>The line under the number; other words fade over, a number in it flows into the new one.</summary>
        public string Caption
        {
            get { return caption.Text; }
            set { caption.Set(value, IsHandleCreated && Visible); }
        }

        public void SetState(RingState s)
        {
            if (s == state && !introPending) return;
            introPending = false;
            var prev = state;
            state = s;
            if (s == RingState.Scanning) Roll(true);

            // The arc sets off from exactly where it is drawn now.
            fromStart = lastStart;
            fromSweep = lastSweep;
            float targetStart, targetSweep;
            Target(s, Sec, out targetStart, out targetSweep);
            // Keep turning clockwise: the target is taken a whole number of turns ahead of the arc.
            startOffset = 360f * (float)Math.Ceiling((fromStart - targetStart) / 360f - 0.001f);
            int ms;
            if ((prev == RingState.Scanning || prev == RingState.Cleaning) && s != RingState.Scanning)
            {
                // A moving arc (spinning, or filling up while cleaning) goes on into place from the speed it has
                // (Hermite: that speed at the start, at rest at the end), far enough ahead that it never has to
                // turn back. Starting from rest instead, it stopped dead for a moment and then set off again.
                ms = prev == RingState.Scanning ? 1000 : 850;
                hermite = true;
                m0Start = Math.Max(0, startVel) * ms / 1000f;
                m0Sweep = sweepVel * ms / 1000f;
                while (targetStart + startOffset - fromStart < m0Start / 3) startOffset += 360;
                travelEase = x => x;
            }
            else
            {
                hermite = false;
                ms = s == RingState.Scanning ? 650 : (s == RingState.Cleaning ? 550 : 850);
                travelEase = Anim.EaseInOut;
            }
            travel = 0;
            // Timed from the display frame the arc was last drawn for, not from now: the first frame of the
            // travel then moves a whole frame's worth (a spinning arc that settles kept stalling for one frame).
            float travelFrom = Sec, travelSec = ms / 1000f;
            Anim.Run(travelKey, ms, t =>
            {
                travel = t >= 1 ? 1 : travelEase(Math.Max(t, Math.Min(1, (Sec - travelFrom) / travelSec)));
                Invalidate();
            }, null, x => x);

            // Dust flies while scanning, cleaning and when ready; a clean ring has none.
            To(dustKey, () => dust, v => dust = v, s == RingState.Done ? 0 : 1, 450, 0);
            // The logo's sparkle pops in once the arc has settled; the "done" sparkles likewise.
            To(readyKey, () => sparkleReady, v => sparkleReady = v, s == RingState.Ready ? 1 : 0, s == RingState.Ready ? 650 : 260, s == RingState.Ready ? ms / 2 : 0);
            To(doneKey, () => sparkleDone, v => sparkleDone = v, s == RingState.Done ? 1 : 0, s == RingState.Done ? 700 : 260, s == RingState.Done ? ms / 3 : 0);
            if (s == RingState.Cleaning && prev != RingState.Cleaning)
            {
                Anim.Cancel(progKey);
                progress = progressTarget = 0;
            }

            bool needsFrames = s == RingState.Scanning || s == RingState.Cleaning;
            if (needsFrames && !running)
            {
                running = true;
                lastStep = -1;
                Anim.Frame(frameKey, () =>
                {
                    if (IsDisposed) return running = false;
                    Step();
                    if (Anim.Shown(this)) Invalidate();
                    // A number still counting keeps the frames going until it arrives.
                    running = state == RingState.Scanning || state == RingState.Cleaning || followBytes;
                    return running;
                });
            }
            Invalidate();
        }

        /// <summary>Once per display frame while frames run: progress and number move by the frame's time.</summary>
        void Step()
        {
            // Seconds kept as float lose precision after a day or so in the tray (steps instead of motion): while the
            // arc is not travelling, the clock is moved back by whole loader cycles — 378 s is 180 cycles of 2.1 s,
            // 126 turns at 120 deg/s and 115 turns of the 230 deg reach — so every phase stays where it was.
            if (travel >= 1 && Sec > 3600)
            {
                const double shift = 378 * 9;
                born += shift * 1000;
                if (lastStep >= 0) lastStep -= (float)shift;
                if (lastPhaseAt >= 0) lastPhaseAt -= shift;
                if (velSec >= 0) velSec -= (float)shift;
            }
            float now = Sec;
            float dt = lastStep < 0 ? 0 : Math.Max(0, Math.Min(0.1f, now - lastStep));
            lastStep = now;
            if (state == RingState.Cleaning && progress < progressTarget)
            {
                // Eases towards the reported value: quick after a big step, never past it, never stop-and-go;
                // a little minimum speed so the last fraction does not crawl.
                progress += (progressTarget - progress) * (1 - (float)Math.Exp(-dt / 0.3f));
                progress = Math.Min(progressTarget, progress + dt * 0.02f);
            }
            if (followBytes)
            {
                double d = bytesTarget - shownBytes;
                shownBytes += d * (1 - Math.Exp(-dt / 0.22f));
                bool there = Math.Abs(bytesTarget - shownBytes) < Math.Max(1, Math.Abs(bytesTarget) * 0.0005);
                if (there) shownBytes = bytesTarget;
                // The figures change a few times a second, each time all the way: every frame another number would only flicker.
                if (number.Still >= (there ? 0 : -60))
                {
                    Roll(true);
                    if (there) followBytes = false;
                }
            }
        }

        /// <summary>Lets the number flow into what it is now.</summary>
        void Roll(bool animate)
        {
            string to = state == RingState.Scanning && targetBytes == 0 ? "…" : L.SizeOnTheWay((long)Math.Round(shownBytes), targetBytes);
            if (to == number.Text) return;
            bool rises = shownBytes >= rolled;
            rolled = shownBytes;
            if (number.Set(to, rises, animate && IsHandleCreated && Visible && number.Text.Length > 0))
                Anim.Run(numKey, RollingNumber.Ms + 40, t => Invalidate(), null, x => x);
            Invalidate();
        }

        double rolled;

        /// <summary>Animates a value from where it is to a target (with an optional delay); growing ones overshoot a little.</summary>
        void To(object key, Func<float> get, Action<float> set, float target, int ms, int delay)
        {
            float from = get();
            if (Math.Abs(from - target) < 0.001f) { Anim.Cancel(key); return; }
            var expect = state;
            Action run = () =>
            {
                if (state != expect) return;   // the state moved on during the delay
                float f = get();
                bool grow = target > f;
                Anim.Run(key, ms, t => { set(f + (target - f) * (grow ? Back(t) : t)); Invalidate(); }, null, grow ? (Func<float, float>)(x => x) : null);
            };
            if (delay > 0) Anim.Delay(delay, run);
            else run();
        }

        /// <summary>From p0 moving at m0 (distance per whole travel) to p1 at rest, t 0..1.</summary>
        static float Hermite(float p0, float p1, float m0, float t)
        {
            t = Math.Max(0, Math.Min(1, t));
            float t2 = t * t, t3 = t2 * t;
            return (2 * t3 - 3 * t2 + 1) * p0 + (t3 - 2 * t2 + t) * m0 + (-2 * t3 + 3 * t2) * p1;
        }

        /// <summary>Overshooting ease for the sparkle "pop".</summary>
        static float Back(float t)
        {
            t = Math.Max(0, Math.Min(1, t));
            const float c1 = 1.70158f, c3 = c1 + 1;
            return 1 + c3 * (float)Math.Pow(t - 1, 3) + c1 * (float)Math.Pow(t - 1, 2);
        }

        /// <summary>Where the arc of a state is at time <paramref name="sec"/> (start may run past 360).</summary>
        void Target(RingState s, float sec, out float start, out float sweep)
        {
            switch (s)
            {
                case RingState.Scanning:
                {
                    // Loader: the head runs ahead during the first half of a cycle, the tail catches up in the
                    // second; the whole arc also turns slowly. Seamless from cycle to cycle.
                    // A gentle sine ease and a longer cycle: the head never moves more than ~8 deg a frame at
                    // 60 Hz (the cubic one shot ~19 deg, which on a big ring showed as steps).
                    const float period = 2.1f, reach = 230f, min = 24f;
                    float cyc = sec / period;
                    float k = (float)Math.Floor(cyc), u = cyc - k;
                    float head = reach * Anim.SineInOut(Math.Min(1, u * 2));
                    float tail = reach * Anim.SineInOut(Math.Max(0, u * 2 - 1));
                    start = Logo.SolidStart + sec * 120 + k * reach + tail;
                    sweep = min + head - tail;
                    return;
                }
                case RingState.Cleaning:
                    start = Logo.SolidStart;
                    sweep = Math.Max(4, 360 * progress);
                    return;
                case RingState.Done:
                    start = Logo.SolidStart;
                    sweep = 360;
                    return;
                default:
                    start = Logo.SolidStart;
                    sweep = Logo.SolidSweep;
                    return;
            }
        }

        /// <summary>The number in the middle flows into the new one. count: by way of what lies between (a total that grows while it is looked at).</summary>
        public void SetBytes(long bytes, bool count = true)
        {
            targetBytes = bytes;
            // Frames run while scanning and cleaning: the number follows the latest total there.
            if (count && running && (state == RingState.Scanning || state == RingState.Cleaning))
            {
                bytesTarget = bytes;
                followBytes = true;
                return;
            }
            followBytes = false;
            shownBytes = bytesTarget = bytes;
            Roll(true);
        }

        /// <summary>Another language: the same number in its words.</summary>
        public void Retell() { Roll(false); }

        public void Settle() { number.Settle(); caption.Settle(); }

        /// <summary>Cleaning progress 0..1; the arc glides to it (it never moves backwards).</summary>
        public void SetProgress(float value)
        {
            value = Math.Max(0, Math.Min(1, value));
            if (value <= progressTarget) return;
            progressTarget = value;
            // No frames running (not cleaning): shown as it is.
            if (!running || state != RingState.Cleaning) { progress = value; Invalidate(); }
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); if (Clickable) hover.To(1, 140); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover.To(0, 260); press.To(0, 160); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (Clickable && e.Button == MouseButtons.Left) press.To(1, 80); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); press.To(0, 220); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            var g = e.Graphics;
            Color bg = ParentBg;
            g.Clear(bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            float scale = 1 + hover.Value * 0.02f - press.Value * 0.03f;
            float ring = RingSize * scale;
            if (ring < 4) return;
            float stroke = Math.Max(S(8), ring * 0.055f);
            var c = new PointF(Width / 2f, Height / 2f);
            float radius = ring / 2 - stroke / 2;
            float sec = Sec;
            Color violet = Logo.Violet;

            // Dust drifts while the ring works and stays where it is while idle (no jump either way).
            if (lastPhaseAt >= 0 && (state == RingState.Scanning || state == RingState.Cleaning))
                phase = (phase + (float)(sec - lastPhaseAt) * (state == RingState.Scanning ? 1.6f : 1.4f)) % 1f;
            lastPhaseAt = sec;

            // soft glow behind the ring on hover
            Color inner = Anim.Blend(bg, violet, 0.06f * hover.Value);
            if (hover.Value > 0.01f)
                using (var b = new SolidBrush(inner))
                    g.FillEllipse(b, c.X - ring / 2 - S(6), c.Y - ring / 2 - S(6), ring + S(12), ring + S(12));

            // track
            using (var pen = new Pen(Anim.Blend(bg, p.IsDark ? p.SurfaceAlt : p.Pressed, 0.9f), stroke))
                g.DrawEllipse(pen, c.X - radius, c.Y - radius, radius * 2, radius * 2);

            // ----- the arc -----
            float ts, tw;
            Target(state, sec, out ts, out tw);
            float start, sweep;
            if (hermite)
            {
                start = Hermite(fromStart, ts + startOffset, m0Start, travel);
                sweep = Math.Max(0, Math.Min(360, Hermite(fromSweep, tw, m0Sweep, travel)));
            }
            else
            {
                start = Anim.Lerp(fromStart, ts + startOffset, travel);
                sweep = Math.Max(0, Anim.Lerp(fromSweep, tw, travel));
            }
            if (travel >= 1)
            {
                // Settled: forget the extra turns so the numbers stay small.
                startOffset = 0;
                start = ts;
                sweep = Math.Max(0, tw);
                hermite = false;
            }
            // The speed as drawn, for a settle that keeps it (turns taken off count as nothing).
            float dtv = sec - velSec;
            if (dtv > 0.004f && dtv < 0.2f)
            {
                float ds = start - velStart;
                ds -= 360f * (float)Math.Round(ds / 360f);
                startVel = ds / dtv;
                sweepVel = (sweep - velSweep) / dtv;
            }
            else if (dtv >= 0.2f) startVel = sweepVel = 0;
            velSec = sec;
            velStart = start;
            velSweep = sweep;
            lastStart = start % 360f;
            if (lastStart < 0) lastStart += 360;
            lastSweep = sweep;
            if (Anim.FrameLog != null) Anim.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "R\t{0:F1}\t{1:F2}\t{2:F2}\t{3}", Anim.Now, start, sweep, state));

            // The mark is drawn from 12 o'clock: turned to where the arc starts now.
            float dustNow = dust * (state == RingState.Cleaning ? Math.Min(1, (1 - progress) * 8) : 1) * Math.Min(1, sweep / 40f);
            var st = g.Save();
            g.TranslateTransform(c.X, c.Y);
            g.RotateTransform(lastStart - Logo.SolidStart);
            g.TranslateTransform(-c.X, -c.Y);
            if (sweep >= 359.6f)
            {
                using (var pen = new Pen(violet, stroke)) g.DrawEllipse(pen, c.X - radius, c.Y - radius, radius * 2, radius * 2);
                if (dustNow > 0.01f) Logo.DrawMark(g, c, ring, stroke, violet, 360, 3, phase, true, dustNow, 0);
            }
            else Logo.DrawMark(g, c, ring, stroke, violet, sweep, 3, phase, true, dustNow, 0);
            g.Restore(st);

            // The logo's sparkle sits in the gap at half past ten; the "done" pair outside the full ring.
            if (sparkleReady > 0.01f) Logo.DrawMark(g, c, ring, stroke, violet, 0, 0, 0, false, 0, sparkleReady);
            if (sparkleDone > 0.01f)
            {
                double a1 = 225 * Math.PI / 180, a2 = 318 * Math.PI / 180;
                float r1 = radius + stroke * 2.2f, r2 = radius + stroke * 1.6f;
                Logo.DrawSparkle(g, new PointF(c.X + r1 * (float)Math.Cos(a1), c.Y + r1 * (float)Math.Sin(a1)), stroke * 1.6f * sparkleDone, violet);
                Logo.DrawSparkle(g, new PointF(c.X + r2 * (float)Math.Cos(a2), c.Y + r2 * (float)Math.Sin(a2)), stroke * 0.95f * Math.Max(0, sparkleDone - 0.15f), violet);
            }

            // ----- the middle: number and caption -----
            if (number.Text.Length == 0) Roll(false);
            if (numFont == null) FitFonts(RingSize);
            int bh = numFont.Height, ch = capFont.Height;
            // Number and caption are centred as one block inside the ring.
            int top = (int)Math.Round(c.Y - (bh + S(2) + ch) / 2f);
            number.Draw(g, numFont, new Rectangle(0, top, Width, bh), p.Text);
            int innerW = (int)(radius * 2 - stroke * 2);
            caption.Draw(g, capFont, new Rectangle((Width - innerW) / 2, top + bh + S(2), innerW, ch), p.TextDim, inner, TextCenter | TextFormatFlags.EndEllipsis);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (numFont != null) numFont.Dispose();
                if (capFont != null) capFont.Dispose();
                number.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
