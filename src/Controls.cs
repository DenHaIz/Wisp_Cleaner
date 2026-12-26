using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Wisp
{
    /// <summary>
    /// A control whose size (not only its drawing) depends on Theme.Scale: called after the zoom
    /// changed, children first, so containers can lay out their already-resized children.
    /// </summary>
    interface IScalable
    {
        void ApplyScale();
    }

    /// <summary>Container that paints its background in one buffered pass (no flashes when children move).</summary>
    class BufferedPanel : Panel
    {
        public BufferedPanel()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.CacheText, true);
        }

        /// <summary>
        /// In a picture of the window every panel first filled all of its place, then the panels in it filled the same
        /// place again, four deep. What such a child covers is left to it. (On the screen Windows leaves the children
        /// out by itself.)
        /// </summary>
        protected override void OnPaintBackground(PaintEventArgs e)
        {
            if (!GdiBitmap.Printing || BackColor.A < 255) { base.OnPaintBackground(e); return; }
            Region rest = null;
            try
            {
                foreach (Control k in Controls)
                {
                    if (!(k is BufferedPanel) || !k.Visible || !k.IsHandleCreated || k.BackColor.A < 255) continue;
                    if (k.Bounds.Contains(ClientRectangle)) return;
                    if (rest == null) rest = new Region(ClientRectangle);
                    rest.Exclude(k.Bounds);
                }
                if (rest == null) { base.OnPaintBackground(e); return; }
                using (var b = new SolidBrush(BackColor)) e.Graphics.FillRegion(b, rest);
            }
            finally { if (rest != null) rest.Dispose(); }
        }
    }

    /// <summary>The surface under a table: round corners like every other card, a little air around the rows.</summary>
    class ListFrame : BufferedPanel
    {
        public ListFrame()
        {
            SetStyle(ControlStyles.ResizeRedraw, true);
            Padding = new Padding(Theme.S(6));
        }

        /// <summary>(OnPaint covers everything.)</summary>
        protected override void OnPaintBackground(PaintEventArgs e) { }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent != null ? Parent.BackColor : Theme.Current.Bg);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.FillRoundFast(e.Graphics, Theme.Current.Surface, new RectangleF(0, 0, Width, Height), Theme.S(10));
        }
    }

    /// <summary>Base for custom-painted, double-buffered controls that follow the current theme.</summary>
    abstract class SkinControl : Control
    {
        protected const TextFormatFlags TextLeft =
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
        protected const TextFormatFlags TextCenter =
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;

        protected SkinControl()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            // (Its own words are kept here, not asked of Windows each time.)
            SetStyle(ControlStyles.CacheText, true);
            // The second of two quick clicks is a click too, not a double click that nothing listens to.
            SetStyle(ControlStyles.StandardDoubleClick, false);
            TabStop = false;
            Font = Theme.UiFont;
        }

        // ---------- keyboard and screen readers ----------

        /// <summary>Reached with Tab and pressed with Space or Enter (Press).</summary>
        protected void UseKeyboard()
        {
            SetStyle(ControlStyles.Selectable, true);
            TabStop = true;
        }

        public virtual AccessibleRole AccessRole { get { return CanSelect ? AccessibleRole.PushButton : AccessibleRole.StaticText; } }
        public virtual string AccessName { get { return Text; } }
        public virtual AccessibleStates AccessState { get { return AccessibleStates.None; } }

        protected override AccessibleObject CreateAccessibilityInstance() { return new SkinAccess(this); }

        /// <summary>What Space and Enter do: a click.</summary>
        public virtual void Press() { if (Enabled) OnClick(EventArgs.Empty); }

        /// <summary>The focus outline shows only once the person moves with the keyboard, as everywhere in Windows.</summary>
        protected bool FocusRing { get { return Focused && ShowFocusCues; } }

        /// <summary>The key message being handled is a repeat of a key held down (it must not press what has just appeared).</summary>
        protected bool KeyRepeats { get; private set; }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x100 /* WM_KEYDOWN */) KeyRepeats = (m.LParam.ToInt64() & 0x40000000) != 0;
            // (A real painting in the middle of a look at the texts draws them.)
            var looking = m.Msg == 0xF /* WM_PAINT */ ? TextDraw.Looking : null;
            if (looking != null) TextDraw.Looking = null;
            try { base.WndProc(ref m); }
            finally { if (looking != null) TextDraw.Looking = looking; }
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnChangeUICues(UICuesEventArgs e) { base.OnChangeUICues(e); if (Focused) Invalidate(); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Handled || !CanSelect || e.Modifiers != Keys.None) return;
            if (e.KeyCode != Keys.Space && e.KeyCode != Keys.Enter) return;
            e.Handled = e.SuppressKeyPress = true;
            if (!KeyRepeats) Press();
        }

        /// <summary>Clicks are the left button's (WinForms raises Click for the right and the middle one too).</summary>
        protected override void OnClick(EventArgs e)
        {
            var m = e as MouseEventArgs;
            if (m == null || m.Button == MouseButtons.Left) base.OnClick(e);
        }

        protected static bool LeftClick(EventArgs e)
        {
            var m = e as MouseEventArgs;
            return m == null || m.Button == MouseButtons.Left;
        }

        protected static void DrawFocus(Graphics g, RectangleF r, float radius)
        {
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float w = Math.Max(1.5f, S(2) * 0.8f);
            using (var path = Theme.RoundRect(new RectangleF(r.X + w / 2, r.Y + w / 2, r.Width - w, r.Height - w), radius))
            using (var pen = new Pen(Theme.Current.Text, w))
                g.DrawPath(pen, path);
            g.SmoothingMode = old;
        }

        protected Color ParentBg
        {
            get { return Parent != null ? Parent.BackColor : Theme.Current.Bg; }
        }

        protected static int S(int v) { return Theme.S(v); }

        protected static int MeasureWidth(string text, Font font)
        {
            return string.IsNullOrEmpty(text) ? 0
                : TextDraw.MeasureText(text, font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width;
        }

        /// <summary>A sign in the middle of its place, as large as those beside text are.</summary>
        protected static void DrawGlyph(Graphics g, string glyph, Rectangle r, Color c, int size = Signs.InText) { Signs.Draw(g, glyph, r, S(size), c); }
    }

    enum ButtonKind { Normal, Danger, Primary, Ghost }

    /// <summary>Rounded button with animated hover, press, enable/disable and appear transitions.</summary>
    class FlatButton : SkinControl, IScalable, ISettles
    {
        public string Glyph;
        public ButtonKind Kind;
        /// <summary>A colour of its own for the text and the glyph (the footer's amber "restart needed"); null: the usual one.</summary>
        public Func<Color> Tint;
        /// <summary>Height in design pixels; the real height follows the zoom.</summary>
        int baseHeight = Theme.ControlH;

        public void SetBaseHeight(int h)
        {
            baseHeight = h;
            Height = S(h);
        }

        public void ApplyScale()
        {
            Height = S(baseHeight);
            Width = PreferredWidth;
        }
        /// <summary>The page's one main button: larger words.</summary>
        public bool Big;
        Font Face { get { return Big ? Theme.HeadFont : Font; } }
        readonly Tweened hover, press, enabledT, appear;

        public FlatButton(string text, string glyph, ButtonKind kind = ButtonKind.Normal)
        {
            flow = new FlowText(Invalidate) { Slide = 6 };
            Text = text;
            Glyph = glyph ?? "";
            Kind = kind;
            UseKeyboard();
            Cursor = Cursors.Hand;
            hover = new Tweened(Invalidate);
            press = new Tweened(Invalidate);
            enabledT = new Tweened(Invalidate, 1f);
            appear = new Tweened(Invalidate, 1f);
            Height = S(baseHeight);
            Width = PreferredWidth;
        }

        /// <summary>
        /// Wide enough for the caption in either language, so buttons keep their size and place when the
        /// language changes; the content is centred inside.
        /// </summary>
        /// <summary>The caption in the other language when it is not a plain pair (it has a number or a name in it).</summary>
        public string AltText;
        /// <summary>Everything it may say, in both languages: it is as wide as the longest and never moves (null: only what it says now).</summary>
        public string[] Captions;

        public int PreferredWidth { get { return WidthFor(Text); } }

        /// <summary>How wide it is when it says this ("": only its sign is left).</summary>
        public int WidthFor(string caption)
        {
            int sign = Glyph.Length > 0 ? S(16) : 0;
            if (string.IsNullOrEmpty(caption)) return S(17) * 2 + sign;
            int text = L.Widest(caption, t => MeasureWidth(t, Face));
            if (!string.IsNullOrEmpty(AltText)) text = Math.Max(text, MeasureWidth(AltText, Face));
            if (Captions != null) foreach (var c in Captions) text = Math.Max(text, MeasureWidth(c, Face));
            return S(17) * 2 + sign + (sign > 0 ? S(8) : 0) + text;
        }

        int GlyphPart { get { return Glyph.Length > 0 ? S(16) + (Text.Length > 0 ? S(8) : 0) : 0; } }

        /// <summary>Fades the button in (used when it becomes visible).</summary>
        public void Appear()
        {
            leaving = false;
            if (!Visible || appear.Value >= 1) appear.Set(0);
            Visible = true;
            appear.To(1, 230);
        }

        bool leaving;

        /// <summary>Fades it out, then hides it.</summary>
        public void Vanish()
        {
            if (!Visible || leaving) return;
            leaving = true;
            appear.To(0, 200, () => { if (!leaving) return; leaving = false; Visible = false; appear.Set(1); });
        }

        public bool Leaving { get { return leaving; } }

        public void Settle()
        {
            flow.Settle();
            enabledT.Set(enabledT.Goal);
            if (!leaving) appear.Set(appear.Goal);
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover.To(1, 120); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover.To(0, 180); press.To(0, 120); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left) press.To(1, 70);
        }

        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); press.To(0, 160); }

        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            enabledT.To(Enabled ? 1 : 0, 160);
            if (!Enabled) { hover.Set(0); press.Set(0); }
            Cursor = Enabled ? Cursors.Hand : Cursors.Default;
        }

        FlowText flow;

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            if (flow == null) flow = new FlowText(Invalidate) { Slide = 6 };
            // A visible button's caption fades over ("Check" → "Install (3)"), its count flows; a hidden one just changes.
            flow.Set(Text, Visible && IsHandleCreated && flow.Text.Length > 0 && Text.Length > 0);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            var g = e.Graphics;
            Color pb = ParentBg;
            g.Clear(pb);
            g.SmoothingMode = SmoothingMode.AntiAlias;

            float h = hover.Value, pr = press.Value;
            Color bg, fg, glyphColor;
            switch (Kind)
            {
                case ButtonKind.Primary:
                    bg = Anim.Blend(Anim.Blend(p.Accent, Color.White, h * 0.12f), Color.Black, pr * 0.15f);
                    fg = glyphColor = p.AccentText;
                    break;
                case ButtonKind.Ghost:
                    bg = Anim.Blend(Anim.Blend(pb, p.Hover, h), p.Pressed, pr * 0.8f);
                    fg = glyphColor = Anim.Blend(p.TextDim, p.Text, h);
                    break;
                default:
                    bg = Anim.Blend(Anim.Blend(p.SurfaceAlt, p.Hover, h), p.Pressed, pr * 0.8f);
                    fg = Kind == ButtonKind.Danger ? Anim.Blend(p.Text, p.Danger, h) : p.Text;
                    glyphColor = Kind == ButtonKind.Danger ? p.Danger : Anim.Blend(p.TextDim, p.Accent, h);
                    break;
            }

            if (Tint != null) fg = glyphColor = Anim.Blend(Tint(), p.Text, h * 0.25f);
            float en = enabledT.Value;
            if (en < 1)
            {
                // (Resting: grey with a trace of the red; its letters stay readable.)
                Color off = Kind == ButtonKind.Primary ? Anim.Blend(p.SurfaceAlt, p.Accent, 0.06f) : Anim.Blend(bg, pb, 0.45f);
                Color dim = Anim.Blend(p.TextDim, off, 0.06f);
                fg = Anim.Blend(dim, fg, en);
                glyphColor = Anim.Blend(dim, glyphColor, en);
                bg = Anim.Blend(off, bg, en);
            }
            float ap = appear.Value;
            if (ap < 1)
            {
                fg = Anim.Blend(pb, fg, ap);
                glyphColor = Anim.Blend(pb, glyphColor, ap);
                bg = Anim.Blend(pb, bg, ap);
            }

            float inset = pr * S(1);
            var r = new RectangleF(0.5f + inset, 0.5f + inset, Width - 1 - 2 * inset, Height - 1 - 2 * inset);
            Theme.FillRound(g, bg, r, S(6));
            if (FocusRing) DrawFocus(g, new RectangleF(0, 0, Width, Height), S(6));

            // (As wide as it is at this moment: the sign glides along with the words.)
            int content = GlyphPart + (Text.Length > 0 ? (int)Math.Round(flow.Width(Face)) : 0);
            int x = Math.Max(S(12), (Width - content) / 2);
            if (Glyph.Length > 0)
            {
                DrawGlyph(g, Glyph, new Rectangle(x, 0, S(16), Height), glyphColor);
                x += S(16) + S(8);
            }
            if (Text.Length > 0) flow.Draw(g, Face, new Rectangle(x, 0, Width - x - S(4), Height), fg, bg, TextLeft);
        }
    }

    /// <summary>Tab strip with an accent underline that slides between tabs.</summary>
    class TabBar : SkinControl, IScalable, IAccessParts
    {
        /// <summary>How long the underline travels, and the pages with it.</summary>
        public const int Slide = Transition.Travel;

        /// <summary>The tabs as they stand, group by group (their numbers stay what they were).</summary>
        int[][] groups = new int[0][];
        int[] order = new int[0];
        readonly List<int> dividers = new List<int>();
        int span;

        public void Arrange(params int[][] byGroup)
        {
            groups = byGroup;
            order = byGroup.SelectMany(x => x).ToArray();
            ApplyScale();
        }

        /// <summary>Where the tab opened last lies from the one before: 1 to the right, -1 to the left.</summary>
        public int Side { get; private set; }

        /// <summary>The tab at a place counted from the left, or -1.</summary>
        public int At(int place) { return place >= 0 && place < order.Length ? order[place] : -1; }

        /// <summary>The room it may take.</summary>
        public int Span
        {
            get { return span; }
            set { if (span != value) { span = value; ApplyScale(); } }
        }

        // ---------- keyboard and screen readers: one stop, the arrows move between tabs ----------

        public override AccessibleRole AccessRole { get { return AccessibleRole.PageTabList; } }
        public override void Press() { }
        public int PartCount { get { return tabs.Count; } }
        public string PartName(int i) { return tabs[i]; }
        public Rectangle PartRect(int i) { return i < rects.Length ? rects[i] : Rectangle.Empty; }
        public AccessibleRole PartRole(int i) { return AccessibleRole.PageTab; }
        public AccessibleStates PartState(int i) { return AccessibleStates.Selectable | (i == selected ? AccessibleStates.Selected : 0); }
        public void PartDo(int i) { SelectedIndex = i; }
        public int PartFocused { get { return selected; } }

        protected override bool IsInputKey(Keys key)
        {
            return key == Keys.Left || key == Keys.Right || base.IsInputKey(key);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Right)
            {
                int i = At(Array.IndexOf(order, selected) + (e.KeyCode == Keys.Left ? -1 : 1));
                if (i >= 0) SelectedIndex = i;
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }

        bool compact;
        /// <summary>A narrow window: icons instead of the names (each name shows as a tip).</summary>
        public bool Compact
        {
            get { return compact; }
            set
            {
                if (compact == value) return;
                compact = value;
                ApplyScale();
            }
        }

        /// <summary>The width with the names shown, whichever way it is now.</summary>
        public int FullWidth { get { return tabs.Sum(t => TabWidth(t)) + Between * Math.Max(0, groups.Length - 1); } }

        /// <summary>The letters the names are written in.</summary>
        public void Write(Font f)
        {
            if (Font == f) return;
            Font = f;
            ApplyScale();
        }

        static int Between { get { return S(32); } }

        int TabWidth(string text) { return MeasureWidth(text, Font) + S(28); }

        readonly SoftTip names = new SoftTip();

        protected override void Dispose(bool disposing)
        {
            if (disposing) names.Dispose();
            base.Dispose(disposing);
        }

        public void ApplyScale()
        {
            Relayout();
            Anim.Cancel(indKey);
            var ind = IndicatorTarget(selected);
            indX = ind.X;
            indW = ind.Width;
            Invalidate();
        }

        readonly List<string> tabs = new List<string>();
        readonly List<string> glyphs = new List<string>();
        readonly List<Tweened> hovers = new List<Tweened>();
        readonly List<Tweened> sels = new List<Tweened>();
        Rectangle[] rects = new Rectangle[0];
        int selected, hoverIdx = -1;
        float indX, indW;
        readonly object indKey = new object();

        public event EventHandler SelectedIndexChanged;

        public TabBar()
        {
            UseKeyboard();
            Font = Theme.LeadBold;
            Cursor = Cursors.Hand;
        }

        /// <summary>Repaints one tab only (hover and selection colours change one tab at a time).</summary>
        void InvalidateTab(int i)
        {
            if (i >= 0 && i < rects.Length) Invalidate(rects[i]);
        }

        public void AddTab(string text, string glyph)
        {
            int i = tabs.Count;
            tabs.Add(text);
            glyphs.Add(glyph);
            hovers.Add(new Tweened(() => InvalidateTab(i)));
            sels.Add(new Tweened(() => InvalidateTab(i), i == selected ? 1 : 0));
            Relayout();
            var ind = IndicatorTarget(selected);
            indX = ind.X;
            indW = ind.Width;
        }

        public void SetTabText(int i, string text)
        {
            tabs[i] = text;
            ApplyScale();
        }

        /// <summary>The strip the underline is drawn in, between two positions (with a pixel to spare).</summary>
        Rectangle UnderlineStrip(float x0, float w0, float x1, float w1)
        {
            int left = (int)Math.Floor(Math.Min(x0, x1)) - S(2), right = (int)Math.Ceiling(Math.Max(x0 + w0, x1 + w1)) + S(2);
            return new Rectangle(left, Height - S(3) - 1, right - left, S(3) + 2);
        }

        void Relayout()
        {
            rects = new Rectangle[tabs.Count];
            dividers.Clear();
            if (order.Length != tabs.Count) return;   // (still being filled)
            int natural = compact ? tabs.Count * S(52) + Between * (groups.Length - 1) : FullWidth;
            // A little more air where there is room; the rest stays free at the right: the names keep together as groups.
            float more = Math.Min(S(8), Math.Max(0, span - natural) / (float)tabs.Count), x = 0;
            foreach (var group in groups)
            {
                if (x > 0) { dividers.Add((int)Math.Round(x + Between / 2f)); x += Between; }
                foreach (int i in group)
                {
                    float w = (compact ? S(52) : TabWidth(tabs[i])) + more;
                    rects[i] = Rectangle.FromLTRB((int)Math.Round(x), 0, (int)Math.Round(x + w), Height);
                    x += w;
                }
            }
            Width = (int)Math.Ceiling(x);
        }

        RectangleF IndicatorTarget(int i)
        {
            // As wide as the name, in the middle of its place.
            var r = rects[i];
            float w = compact ? S(24) : MeasureWidth(tabs[i], Font);
            return new RectangleF(r.X + (r.Width - w) / 2f, 0, w, 0);
        }

        public int SelectedIndex
        {
            get { return selected; }
            set
            {
                if (value == selected || value < 0 || value >= tabs.Count) return;
                int old = selected;
                Side = Array.IndexOf(order, value) > Array.IndexOf(order, old) ? 1 : -1;
                selected = value;
                sels[old].To(0, 180);
                sels[value].To(1, 180);
                float l0 = indX, r0 = indX + indW;
                var target = IndicatorTarget(value);
                bool right = target.X > indX;
                // As long as the page transition: both end on the same frame. The front edge leads and the back edge
                // follows, both starting and landing softly. Only the strip under the tabs is repainted on each frame.
                Anim.Run(indKey, Slide, t =>
                {
                    float px = indX, pw = indW;
                    float front = Anim.SineInOut(Math.Min(1, t / 0.86f)), back = Anim.SineInOut(Math.Max(0, (t - 0.14f) / 0.86f));
                    indX = Anim.Lerp(l0, target.X, right ? back : front);
                    indW = Anim.Lerp(r0, target.Right, right ? front : back) - indX;
                    Invalidate(UnderlineStrip(px, pw, indX, indW));
                }, null, t => t);
                if (SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty);
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            for (int i = 0; i < rects.Length; i++) rects[i].Height = Height;
        }

        int HitTest(Point pt)
        {
            for (int i = 0; i < rects.Length; i++) if (rects[i].Contains(pt)) return i;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int idx = HitTest(e.Location);
            if (idx == hoverIdx) return;
            if (hoverIdx >= 0) hovers[hoverIdx].To(0, 160);
            if (idx >= 0) hovers[idx].To(1, 120);
            hoverIdx = idx;
            names.SetToolTip(this, compact && idx >= 0 ? tabs[idx] : null, compact && idx >= 0 ? tabs[idx] : null, () => idx < rects.Length ? Rectangle.Round(rects[idx]) : ClientRectangle);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hoverIdx >= 0) hovers[hoverIdx].To(0, 160);
            hoverIdx = -1;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            int idx = HitTest(e.Location);
            if (idx >= 0) SelectedIndex = idx;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            var g = e.Graphics;
            Color pb = ParentBg;
            g.Clear(pb);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var clip = e.ClipRectangle;
            // Between the groups: clearly seen, yet quieter than the names.
            foreach (int x in dividers)
                Theme.FillRound(g, Anim.Blend(pb, p.TextDim, 0.6f), new RectangleF(x - S(2) / 2f, Height * 0.25f, S(2), Height * 0.5f), S(1));
            for (int i = 0; i < tabs.Count; i++)
            {
                var r = rects[i];
                // Only the tabs in the area being repainted (the underline's strip, a hovered tab).
                if (!r.IntersectsWith(clip)) continue;
                float h = hovers[i].Value, s = sels[i].Value;
                if (h > 0.01f)
                    Theme.FillRound(g, Anim.Blend(pb, p.Hover, h * 0.7f * (1 - s)),
                        new RectangleF(r.X + S(4), r.Y + S(8), r.Width - S(8), r.Height - S(16)), S(6));
                Color c = Anim.Blend(Anim.Blend(p.TextDim, p.Text, h * 0.7f), p.Text, s);
                if (compact) Signs.Draw(g, glyphs[i], r, S(Signs.InTile), Anim.Blend(c, p.Accent, s));
                // Centred: the tab is as wide as its name in the longer of the two languages.
                else TextDraw.DrawText(g, tabs[i], Font, r, c, TextCenter | (compact ? TextFormatFlags.EndEllipsis : 0));
                if (i == selected && FocusRing) DrawFocus(g, new RectangleF(r.X + S(4), r.Y + S(8), r.Width - S(8), r.Height - S(16)), S(6));
            }
            Theme.FillRound(g, p.Accent, new RectangleF(indX, Height - S(3), indW, S(3)), S(2));
        }
    }

    /// <summary>On/off switch with a sliding knob.</summary>
    class ToggleSwitch : SkinControl, IScalable
    {
        public void ApplyScale()
        {
            Height = S(32);
            Width = S(36) + S(10) + L.Widest(Text, x => MeasureWidth(x, Font)) + S(2);
        }

        bool isChecked;
        readonly Tweened knob, hover, enabledT;
        public event EventHandler CheckedChanged;

        public override AccessibleRole AccessRole { get { return AccessibleRole.CheckButton; } }
        public override AccessibleStates AccessState { get { return isChecked ? AccessibleStates.Checked : AccessibleStates.None; } }

        public ToggleSwitch(string text)
        {
            UseKeyboard();
            Text = text;
            Cursor = Cursors.Hand;
            knob = new Tweened(Invalidate);
            hover = new Tweened(Invalidate);
            enabledT = new Tweened(Invalidate, 1f);
            Height = S(32);
            Width = S(36) + S(10) + L.Widest(text, t => MeasureWidth(t, Font)) + S(2);
        }

        /// <summary>Its words are as clear while it is off.</summary>
        public bool Clear;

        /// <summary>The switch itself. k: how far on it is; h: how much under the pointer; dim: how much it steps back.</summary>
        public static void Draw(Graphics g, RectangleF tr, float k, float h, Color back, float dim)
        {
            var p = Theme.Current;
            Color track = Anim.Blend(Anim.Blend(p.SurfaceAlt, p.Hover, h), p.Accent, k);
            Theme.FillRound(g, Anim.Blend(track, back, dim), tr, tr.Height / 2);
            Theme.DrawRound(g, Anim.Blend(Anim.Blend(Anim.Blend(p.Border, p.TextDim, 0.45f + 0.35f * h), p.Accent, k), back, dim), tr, tr.Height / 2);
            float d = tr.Height - S(8), x = Anim.Lerp(tr.X + S(4), tr.Right - S(4) - d, k);
            using (var b = new SolidBrush(Anim.Blend(Anim.Blend(p.TextDim, Color.White, k), back, dim)))
                g.FillEllipse(b, x, tr.Y + S(4), d, d);
        }

        /// <summary>The free room after its words (it is as wide as they are in the longer language).</summary>
        public int Slack { get { return Math.Max(0, Width - S(36) - S(10) - MeasureWidth(Text, Font) - S(2)); } }

        public bool Checked
        {
            get { return isChecked; }
            set
            {
                if (value == isChecked) return;
                isChecked = value;
                knob.To(value ? 1 : 0, 200);
                if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
            }
        }

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            Width = S(36) + S(10) + L.Widest(Text, x => MeasureWidth(x, Font)) + S(2);
            Invalidate();
        }

        protected override void OnClick(EventArgs e) { base.OnClick(e); if (Enabled && LeftClick(e)) Checked = !Checked; }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); if (Enabled) hover.To(1, 120); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover.To(0, 180); }

        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            enabledT.To(Enabled ? 1 : 0, 180);
            if (!Enabled) hover.Set(0);
            Cursor = Enabled ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            var g = e.Graphics;
            Color pb = ParentBg;
            g.Clear(pb);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float k = knob.Value, h = hover.Value, dim = (1 - enabledT.Value) * 0.25f;
            int tw = S(36), th = S(20);
            var tr = new RectangleF(0.5f, (Height - th) / 2f, tw, th);
            Draw(g, tr, k, h, pb, dim);
            if (FocusRing) DrawFocus(g, new RectangleF(0, tr.Y - S(2), Width, th + S(4)), S(6));
            TextDraw.DrawText(g, Text, Font, new Rectangle(tw + S(10), 0, Width - tw - S(10), Height),
                Anim.Blend(Anim.Blend(p.TextDim, p.Text, Clear ? 1 : Math.Max(h, k)), pb, dim), TextLeft);
        }
    }

    /// <summary>Segmented selector with a sliding highlight (used for the theme choice).</summary>
    class Segmented : SkinControl, IScalable, IAccessParts
    {
        public void ApplyScale() { FitSize(); }

        public override AccessibleRole AccessRole { get { return AccessibleRole.Grouping; } }
        public override void Press() { }
        public int PartCount { get { return texts.Length; } }
        public string PartName(int i) { return texts[i]; }
        public Rectangle PartRect(int i) { return new Rectangle((int)segX[i], 0, (int)segW[i], Height); }
        public AccessibleRole PartRole(int i) { return AccessibleRole.RadioButton; }
        public AccessibleStates PartState(int i) { return i == selected ? AccessibleStates.Checked : AccessibleStates.None; }
        public void PartDo(int i) { SelectedIndex = i; }
        public int PartFocused { get { return selected; } }

        protected override bool IsInputKey(Keys key)
        {
            return key == Keys.Left || key == Keys.Right || base.IsInputKey(key);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Right)
            {
                int i = selected + (e.KeyCode == Keys.Left ? -1 : 1);
                if (i >= 0 && i < texts.Length) SelectedIndex = i;
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }

        readonly string[] texts, glyphs;
        readonly Tweened[] hovers;
        int selected, hoverIdx = -1;
        float pill;
        readonly object pillKey = new object();
        public event EventHandler SelectedIndexChanged;

        readonly Tweened enabledT;

        /// <summary>Where the part chosen last lies from the one before: 1 to the right, -1 to the left.</summary>
        public int Side { get; private set; }

        public Segmented(string[] texts, string[] glyphs, int selected)
        {
            UseKeyboard();
            enabledT = new Tweened(Invalidate, 1f);
            this.texts = texts;
            this.glyphs = glyphs;
            this.selected = selected;
            pill = selected;
            hovers = new Tweened[texts.Length];
            for (int i = 0; i < texts.Length; i++) hovers[i] = new Tweened(Invalidate);
            Cursor = Cursors.Hand;
            FitSize();
        }

        public void SetTexts(string[] newTexts)
        {
            Array.Copy(newTexts, texts, texts.Length);
            FitSize();
            Invalidate();
        }

        /// <summary>Left edge and width of each segment: as wide as its own text, so short ones take no extra room.</summary>
        float[] segX = new float[0], segW = new float[0];

        void FitSize()
        {
            segX = new float[texts.Length];
            segW = new float[texts.Length];
            // Equal pads, but never narrower than a glyph-only segment.
            float x = S(3);
            for (int i = 0; i < texts.Length; i++)
            {
                segX[i] = x;
                segW[i] = Math.Max(S(40), (texts[i].Length > 0 ? L.Widest(texts[i], t => MeasureWidth(t, Font)) : 0) + S(32) + (HasGlyphs ? S(22) : 0));
                x += segW[i];
            }
            Size = new Size((int)Math.Ceiling(x) + S(3), S(Theme.ControlH));
        }

        /// <summary>Where the selection pill is for a fractional position (it slides and resizes between segments).</summary>
        void PillAt(float at, out float x, out float w)
        {
            int a = Math.Max(0, Math.Min(texts.Length - 1, (int)Math.Floor(at)));
            int b = Math.Min(texts.Length - 1, a + 1);
            float t = Math.Max(0, Math.Min(1, at - a));
            x = Anim.Lerp(segX[a], segX[b], t);
            w = Anim.Lerp(segW[a], segW[b], t);
        }

        public int SelectedIndex
        {
            get { return selected; }
            set
            {
                if (value == selected) return;
                Side = value > selected ? 1 : -1;
                selected = value;
                float from = pill;
                // Sine ease: the pill's fastest step is about half the cubic one's, so it glides evenly.
                Anim.Run(pillKey, 240, t => { pill = Anim.Lerp(from, value, t); Invalidate(); }, null, Anim.SineInOut);
                if (SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty);
            }
        }

        bool HasGlyphs
        {
            get
            {
                foreach (string gl in glyphs) if (!string.IsNullOrEmpty(gl)) return true;
                return false;
            }
        }

        int HitTest(Point pt)
        {
            for (int i = 0; i < texts.Length; i++)
                if (pt.X >= segX[i] && pt.X < segX[i] + segW[i]) return i;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int idx = HitTest(e.Location);
            if (idx == hoverIdx) return;
            if (hoverIdx >= 0) hovers[hoverIdx].To(0, 160);
            if (idx >= 0) hovers[idx].To(1, 120);
            hoverIdx = idx;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hoverIdx >= 0) hovers[hoverIdx].To(0, 160);
            hoverIdx = -1;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (!Enabled || e.Button != MouseButtons.Left) return;
            int idx = HitTest(e.Location);
            if (idx >= 0) SelectedIndex = idx;
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            enabledT.To(Enabled ? 1 : 0, 180);
            Cursor = Enabled ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            var g = e.Graphics;
            Color pb = ParentBg;
            g.Clear(pb);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float dim = (1 - enabledT.Value) * 0.25f;
            var outer = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
            Theme.FillRound(g, Anim.Blend(p.SurfaceAlt, pb, dim), outer, S(8));
            float px, pw;
            PillAt(pill, out px, out pw);
            // A quiet pill: the accent belongs to the one main button of the page.
            Theme.FillRound(g, Anim.Blend(p.IsDark ? p.Pressed : p.Surface, pb, dim), new RectangleF(px, S(3), pw, Height - S(6)), S(6));
            if (FocusRing) DrawFocus(g, new RectangleF(px, S(3), pw, Height - S(6)), S(6));
            for (int i = 0; i < texts.Length; i++)
            {
                float on = Math.Max(0, 1 - Math.Abs(pill - i));
                Color c = Anim.Blend(Anim.Blend(Anim.Blend(p.TextDim, p.Text, Enabled ? hovers[i].Value : 0), p.Text, on), pb, dim);
                float sw = segW[i];
                int content = MeasureWidth(texts[i], Font) + (HasGlyphs && texts[i].Length > 0 ? S(22) : 0) + (HasGlyphs && texts[i].Length == 0 ? S(16) : 0);
                int x = (int)Math.Round(segX[i] + (sw - content) / 2);
                if (HasGlyphs)
                {
                    DrawGlyph(g, glyphs[i], new Rectangle(x, 0, S(16), Height), c);
                    x += S(22);
                }
                TextDraw.DrawText(g, texts[i], Font, new RectangleF(x, 0, sw, Height), c, TextLeft);
            }
        }
    }

    /// <summary>Search field: borderless TextBox inside a rounded frame whose border lights up on focus.</summary>
    class SearchBox : SkinControl, IScalable
    {
        public void ApplyScale()
        {
            Height = S(Theme.ControlH);
            PerformLayout();
        }

        /// <summary>Shows a hint while it is empty. (Windows' own one is hardly readable on a dark background.)</summary>
        sealed class HintBox : TextBox
        {
            string hint = "";
            public string Hint { get { return hint; } set { hint = value; AccessibleName = value; Invalidate(); } }

            protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); if (TextLength < 2) Invalidate(); }

            protected override void WndProc(ref Message m)
            {
                base.WndProc(ref m);
                bool print = m.Msg == 0x0318 /* WM_PRINTCLIENT */;
                if (m.Msg != 0x000F /* WM_PAINT */ && !print || TextLength > 0 || hint.Length == 0) return;
                using (var g = print ? Graphics.FromHdc(m.WParam) : Graphics.FromHwnd(Handle))
                    TextDraw.DrawText(g, hint, Font, new Rectangle(1, 0, Width - 1, Height), Theme.Current.TextDim, TextLeft & ~TextFormatFlags.VerticalCenter);
            }
        }

        readonly HintBox box = new HintBox();
        readonly Tweened focus, hover;

        public SearchBox()
        {
            focus = new Tweened(Invalidate);
            hover = new Tweened(Invalidate);
            box.BorderStyle = BorderStyle.None;
            box.Font = Theme.UiFont;
            box.GotFocus += (s, e) => focus.To(1, 130);
            box.LostFocus += (s, e) => focus.To(0, 180);
            box.MouseEnter += (s, e) => hover.To(1, 120);
            box.MouseLeave += (s, e) => hover.To(0, 180);
            box.TextChanged += (s, e) => OnTextChanged(e);
            box.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Escape) { box.Clear(); e.SuppressKeyPress = true; }
            };
            Controls.Add(box);
            Cursor = Cursors.IBeam;
            Size = new Size(S(300), S(Theme.ControlH));
        }

        public override string Text
        {
            get { return box == null ? "" : box.Text; }
            set { if (box != null) box.Text = value; }
        }

        /// <summary>The hint shown while the box is empty.</summary>
        public void SetCue(string text) { box.Hint = text; }

        public void FocusBox()
        {
            box.Focus();
            box.SelectAll();
        }

        public void ApplyTheme()
        {
            box.BackColor = Theme.Current.Surface;
            box.ForeColor = Theme.Current.Text;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); box.Focus(); }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover.To(1, 120); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover.To(0, 180); }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            int left = S(34);
            box.SetBounds(left, TextDraw.LineTop(box.Font, Height), Math.Max(10, Width - left - S(10)), box.PreferredHeight);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            var g = e.Graphics;
            g.Clear(ParentBg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
            Theme.FillRound(g, p.Surface, r, S(6));
            Color border = Anim.Blend(Anim.Blend(p.Surface, p.TextDim, hover.Value * 0.35f), p.Accent, focus.Value);
            Theme.DrawRound(g, border, r, S(6));
            if (focus.Value > 0.01f)
            {
                // Soft outer ring that fades in with focus.
                var ring = new RectangleF(1.5f, 1.5f, Width - 3, Height - 3);
                Theme.DrawRound(g, Anim.Blend(p.Surface, p.Accent, focus.Value * 0.35f), ring, S(5));
            }
            DrawGlyph(g, "@search", new Rectangle(S(10), 0, S(16), Height), Anim.Blend(p.TextDim, p.Accent, focus.Value));
        }
    }

    /// <summary>
    /// The footer's progress bar: it fills smoothly as the running job goes on (a stage whose share is unknown
    /// creeps at its expected pace), a soft light runs along the filled part so a slow step still looks alive,
    /// and at the end the bar fills up, rolls into a circle and a tick is drawn in it. A failed job turns the
    /// bar red and fades. One timeline painted per display frame, no text of its own: nothing jumps or flickers.
    /// </summary>
    class TaskBar : SkinControl
    {
        enum Mode { Idle, Run, Done, Fail, Quiet }

        readonly object frameKey = new object();
        Mode mode = Mode.Idle;
        float shown, alpha;
        double last = -1, endAt = -1, begun;
        /// <summary>A job shorter than this (ms) is not shown.</summary>
        public const int Short = 450;

        /// <summary>The job the bar follows (null between two of them).</summary>
        public Func<Activity> Source;

        bool seen;
        /// <summary>Something of it is on screen (it always has its place, mostly empty).</summary>
        public bool Seen { get { return seen; } }
        public event Action SeenChanged;

        void Tell()
        {
            bool now = mode != Mode.Idle && alpha > 0;
            if (now == seen) return;
            seen = now;
            if (SeenChanged != null) SeenChanged();
        }

        /// <summary>A job started: from an empty bar unless one is already filling.</summary>
        public void Begin()
        {
            if (mode != Mode.Run)
            {
                shown = 0;
                endAt = -1;
                // (Right after another one the bar is still there: it goes on.)
                begun = alpha > 0 ? Anim.Now - Short : Anim.Now;
            }
            mode = Mode.Run;
            Loop();
        }

        /// <summary>The last job ended: the tick (ok), the red fade, or (stopped by the person) a plain fade.</summary>
        public void Finish(bool ok, bool stopped = false)
        {
            if (mode != Mode.Run) return;
            if (alpha <= 0.01f && ok) { mode = Mode.Idle; return; }
            if (!ok) alpha = Math.Max(alpha, 0.3f);
            mode = stopped ? Mode.Quiet : ok ? Mode.Done : Mode.Fail;
            endAt = -1;
            Loop();
        }

        void Loop()
        {
            last = -1;
            Anim.Frame(frameKey, Step);
        }

        // After the bar is full (ms): roll into a circle, draw the tick, hold, fade. A failure: red, hold, fade.
        const double Roll = 340, Tick = 380, Hold = 1300, Fade = 450, FailHold = 900;

        bool Step()
        {
            if (IsDisposed) return false;
            double now = Anim.FrameNow;
            float dt = last < 0 ? 16 : (float)Math.Max(0, Math.Min(60, now - last));
            last = now;
            if (mode == Mode.Idle) { alpha = 0; Tell(); Invalidate(); return false; }
            // A job of a moment shows nothing: a bar that flashes up and goes says nothing and catches the eye.
            if (mode == Mode.Run && now - begun > Short) alpha = Math.Min(1, alpha + dt / 300f);
            Tell();
            float target = shown;
            if (mode == Mode.Run)
            {
                var a = Source != null ? Source() : null;
                // Never visibly back, never full before the end.
                if (a != null) target = Math.Max(shown, Math.Min(0.985f, a.Value));
            }
            else if (mode == Mode.Done) target = 1;
            // Eased follow: quick to catch up with a jump, calm on a creep.
            shown += (target - shown) * (float)(1 - Math.Exp(-dt / (mode == Mode.Done ? 110.0 : 260.0)));
            if (mode == Mode.Done && endAt < 0 && shown > 0.995f) { shown = 1; endAt = now; }
            if ((mode == Mode.Fail || mode == Mode.Quiet) && endAt < 0) endAt = now;
            if (mode != Mode.Run && endAt >= 0)
            {
                double t = now - endAt, total = mode == Mode.Done ? Roll + Tick + Hold : FailHold;
                if (t > total) alpha = (float)Math.Max(0, 1 - (t - total) / Fade);
                if (t > total + Fade) { mode = Mode.Idle; alpha = 0; Tell(); Invalidate(); return false; }
            }
            if (Anim.Shown(this)) Invalidate();
            return true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Color bg = ParentBg;
            g.Clear(bg);
            if (mode == Mode.Idle || alpha <= 0.01f) return;
            var p = Theme.Current;
            float a = Anim.EaseOut(alpha);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float h = Math.Max(5f, S(8)), d = Math.Min(Height - S(2), S(24));
            float y = (Height - h) / 2f, w = Width - S(2);
            double t = endAt >= 0 ? Anim.FrameNow - endAt : -1;
            Color accent = p.Accent;
            if (mode == Mode.Fail) accent = Anim.Blend(p.Accent, p.Danger, (float)Math.Min(1, Math.Max(0, t) / 250));

            if (mode == Mode.Done && t >= 0)
            {
                // Roll: the bar shrinks towards its right end and thickens into a circle; then the tick is drawn.
                float k = Anim.EaseInOut((float)Math.Min(1, t / Roll));
                float rh = h + (d - h) * k, rw = w + (d - w) * k;
                var r = new RectangleF(S(1) + w - rw, (Height - rh) / 2f, rw, rh);
                float tk = (float)Math.Max(0, Math.Min(1, (t - Roll) / Tick));
                // The colour turns green only once it is a small circle, as the tick starts (no muddy mid-blend on a long bar).
                using (var path = Theme.RoundRect(r, rh / 2))
                using (var b = new SolidBrush(Anim.Blend(bg, Anim.Blend(accent, p.Success, Anim.EaseOut(Math.Min(1, tk / 0.5f))), a)))
                    g.FillPath(b, path);
                if (tk > 0)
                {
                    var c = new RectangleF(S(1) + w - d, (Height - d) / 2f, d, d);
                    var p1 = new PointF(c.X + d * 0.28f, c.Y + d * 0.53f);
                    var p2 = new PointF(c.X + d * 0.44f, c.Y + d * 0.68f);
                    var p3 = new PointF(c.X + d * 0.73f, c.Y + d * 0.35f);
                    float e1 = Anim.EaseOut(Math.Min(1, tk / 0.4f)), e2 = Anim.EaseOut(Math.Max(0, (tk - 0.4f) / 0.6f));
                    using (var pen = new Pen(Anim.Blend(bg, Color.White, a), Math.Max(1.6f, d * 0.12f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                    {
                        if (e2 <= 0) g.DrawLine(pen, p1, new PointF(Anim.Lerp(p1.X, p2.X, e1), Anim.Lerp(p1.Y, p2.Y, e1)));
                        else g.DrawLines(pen, new[] { p1, p2, new PointF(Anim.Lerp(p2.X, p3.X, e2), Anim.Lerp(p2.Y, p3.Y, e2)) });
                    }
                }
                g.SmoothingMode = SmoothingMode.None;
                return;
            }

            var track = new RectangleF(S(1), y, w, h);
            using (var path = Theme.RoundRect(track, h / 2))
            using (var b = new SolidBrush(Anim.Blend(bg, p.Border, a)))
                g.FillPath(b, path);
            float fw = Math.Max(h, w * Math.Max(0, Math.Min(1, shown)));
            var fill = new RectangleF(S(1), y, fw, h);
            using (var path = Theme.RoundRect(fill, h / 2))
            {
                using (var b = new SolidBrush(Anim.Blend(bg, accent, a)))
                    g.FillPath(b, path);
                if (mode == Mode.Run && fw > h * 2)
                {
                    // A soft light runs along the filled part every 2.4 s.
                    float band = S(70);
                    float x = (float)(Anim.FrameNow % 2400 / 2400) * (fw + band) - band;
                    var lr = new RectangleF(S(1) + x, y, band, h);
                    using (var lb = new LinearGradientBrush(new RectangleF(lr.X - 1, lr.Y - 1, lr.Width + 2, lr.Height + 2), Color.Transparent, Color.Transparent, LinearGradientMode.Horizontal))
                    {
                        lb.InterpolationColors = new ColorBlend
                        {
                            Positions = new[] { 0f, 0.5f, 1f },
                            Colors = new[] { Color.FromArgb(0, Color.White), Color.FromArgb((int)(64 * a), Color.White), Color.FromArgb(0, Color.White) },
                        };
                        var state = g.Save();
                        using (var region = new Region(path))
                        {
                            g.SetClip(region, CombineMode.Intersect);
                            g.FillRectangle(lb, lr);
                        }
                        g.Restore(state);
                    }
                }
            }
            g.SmoothingMode = SmoothingMode.None;
        }
    }

    enum ToastKind { Success, Info, Error }

    /// <summary>Notification that comes up in the bottom-right corner and hides itself.</summary>
    class Toast : SkinControl, IFloating
    {
        readonly Tweened show;
        readonly Timer hideTimer = new Timer();
        ToastKind kind;
        int targetTop;

        public override AccessibleRole AccessRole { get { return AccessibleRole.Alert; } }

        public Toast()
        {
            show = new Tweened(OnShowStep);
            hideTimer.Tick += (s, e) => Hide(true);
            Visible = false;
            Cursor = Cursors.Hand;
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

        public void Show(string text, ToastKind kind, Point bottomRight)
        {
            Text = text;
            this.kind = kind;
            Fit(bottomRight);
            if (!Visible) show.Set(0);
            Visible = true;
            BringToFront();
            show.To(1, 230);
            hideTimer.Stop();
            // Long enough to read: about 15 characters a second on top of the time to notice it.
            hideTimer.Interval = Math.Min(12000, (kind == ToastKind.Error ? 4000 : 2000) + text.Length * 65);
            hideTimer.Start();
            Invalidate();
            AccessibilityNotifyClients(AccessibleEvents.Show, -1);
        }

        const TextFormatFlags Wrap = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis |
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;

        /// <summary>As wide as the text needs, up to a limit; a longer text wraps (up to four lines).</summary>
        void Fit(Point bottomRight)
        {
            int most = Math.Max(S(200), Math.Min(S(520), bottomRight.X - S(28)));
            int w = Math.Min(most, MeasureWidth(Text, Font) + S(60));
            int line = TextDraw.MeasureText("Ag", Font, Size.Empty, Wrap).Height;
            int h = Math.Min(line * 4, TextDraw.MeasureText(Text, Font, new Size(w - S(58), 0), Wrap).Height);
            Size = new Size(w, Math.Max(S(44), h + S(24)));
            Left = bottomRight.X - w;
            targetTop = bottomRight.Y - Height;
            var oldRegion = Region;
            using (var path = Theme.RoundRect(new RectangleF(0, 0, Width, Height), S(10)))
                Region = new Region(path);
            if (oldRegion != null) oldRegion.Dispose();   // the setter does not free the old one
        }

        public void Reposition(Point bottomRight)
        {
            if (!Visible) return;
            // The width, the zoom or both may have changed.
            Fit(bottomRight);
            OnShowStep();
        }

        void Hide(bool animate)
        {
            hideTimer.Stop();
            if (!animate) { Visible = false; return; }
            show.To(0, 180, () => Visible = false);
        }

        void OnShowStep()
        {
            if (Top != targetTop) Top = targetTop;
            Layer.Alpha(this, show.Value);
        }

        protected override void OnClick(EventArgs e) { base.OnClick(e); if (LeftClick(e)) Hide(true); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            // The same card as the tips: tinted, a thin edge, a bar in the colour of the news.
            Color accent = kind == ToastKind.Error ? p.Danger : (kind == ToastKind.Success ? p.Success : p.Accent), fg = p.Text;
            Color bg = Anim.Blend(p.IsDark ? p.Hover : p.Surface, accent, p.IsDark ? 0.07f : 0.04f);
            g.Clear(bg);
            using (var path = Theme.RoundRect(new RectangleF(0.5f, 0.5f, Width - 1, Height - 1), S(10)))
            using (var pen = new Pen(Anim.Blend(p.Border, accent, 0.55f)))
                g.DrawPath(pen, path);
            Theme.FillRound(g, accent, new RectangleF(S(5), S(12), S(3), Height - S(24)), S(2));
            string glyph = kind == ToastKind.Error ? "@error" : (kind == ToastKind.Success ? "@done" : "@info");
            DrawGlyph(g, glyph, new Rectangle(S(16), 0, S(18), Height), accent, Signs.InTile);
            int th = Math.Min(Height - S(8), TextDraw.MeasureText(Text, Font, new Size(Width - S(56), 0), Wrap).Height);
            TextDraw.DrawText(g, Text, Font, new Rectangle(S(44), (Height - th) / 2, Width - S(56), th), fg, Wrap);
        }
    }
}
