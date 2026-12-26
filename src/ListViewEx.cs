using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Wisp
{
    enum RowKind { Normal, Dim, Danger, Header }

    /// <summary>Rows whose columns sort by a value rather than by their text (sizes, dates).</summary>
    interface ISortable
    {
        /// <summary>A comparable key for the column, or null to sort by the text.</summary>
        IComparable SortKey(int column);
    }

    /// <summary>Rows of a list with check boxes (CheckBoxesEx) implement this on their Tag.</summary>
    interface ICheckRow
    {
        bool Checked { get; set; }
        bool Checkable { get; }
    }

    /// <summary>Rows with a picture of their own (a program's icon) instead of a sign; the pictures are in ThemedListView.Icons.</summary>
    interface IIconRow
    {
        string IconPath { get; }
    }

    /// <summary>What the list needs to draw a row: text color, sign and status dot.</summary>
    interface IRowInfo
    {
        RowKind RowKind { get; }
        /// <summary>The sign before its name ("" = the list's own).</summary>
        string Sign { get; }
        /// <summary>0 = none, 1 = ok (green), 2 = off (gray), 3 = problem (red), 4 = news (accent), 5 = attention (amber).</summary>
        int Dot { get; }
    }

    /// <summary>
    /// Owner-drawn details ListView: themed header and rows, status dots, signs of their kinds,
    /// animated hover/selection, row flash after an action and fade-out on removal.
    /// </summary>
    class ThemedListView : ListView, IScalable
    {
        /// <summary>Row height and columns follow the zoom (the font is switched by the window).</summary>
        public void ApplyScale()
        {
            var old = SmallImageList;
            SmallImageList = new ImageList { ImageSize = new Size(1, Theme.S(30)) };
            if (old != null) old.Dispose();
            FitLastColumn();
            FitRows();
            if (skeleton != null && skeleton.Visible) PlaceSkeleton();
            Invalidate();
        }

        /// <summary>A list a row or two longer than its place gives up a little air in every row, and needs no scrolling.</summary>
        internal void FitRows()
        {
            if (!IsHandleCreated || SmallImageList == null || IsDisposed) return;
            int now = SmallImageList.ImageSize.Height, want = S(30), all = Items.Count;
            if (all > 0)
            {
                int more = Items[0].Bounds.Height - now, room = ClientSize.Height - HeaderBottom();
                if (more < 0) return;
                if (all * (want + more) > room && all * (S(26) + more) <= room) want = room / all - more;
                else if (all * (want + more) > room)
                {
                    // A longer list ends with a whole row: the rows share what would be left of one. (While the border is dragged they stand as they are.)
                    if (Page.Dragged) return;
                    int whole = room / (want + more);
                    if (whole > 3) want = room / whole - more;
                }
            }
            if (want == now) return;
            var old = SmallImageList;
            SmallImageList = new ImageList { ImageSize = new Size(1, want) };
            old.Dispose();
        }

        public int DotColumn = -1;
        public string EmptyText = "";
        /// <summary>Optional large glyph drawn above EmptyText.</summary>
        public string EmptyGlyph = "";
        public int SortColumn;
        public bool SortDesc;
        public bool[] Numeric = new bool[0];
        /// <summary>Own animated check boxes in the first column; a click on a row toggles it.</summary>
        public bool CheckBoxesEx;
        public bool IconColumn = true;
        public bool SortEnabled = true;
        /// <summary>Glyph drawn when a row has no icon.</summary>
        public string DefaultGlyph = "@file";
        /// <summary>Pictures of rows (IIconRow), by their key; a row without one shows its sign.</summary>
        public Dictionary<string, Bitmap> Icons;
        /// <summary>When set, columns share the width in these proportions instead of only stretching the last one.</summary>
        public float[] ColumnWeights;
        /// <summary>A column kept for sorting and searching but not shown (weighted columns only); -1: none.</summary>
        public int HiddenColumn = -1;
        /// <summary>Optional minimum widths (unscaled px) for weighted columns.</summary>
        public int[] ColumnMins;
        public event EventHandler CheckChanged;
        SkeletonRows skeleton;
        HeaderFiller headerFiller;
        bool loading;
        readonly Dictionary<ListViewItem, float> chk = new Dictionary<ListViewItem, float>();

        readonly Dictionary<ListViewItem, float> hover = new Dictionary<ListViewItem, float>();
        readonly Dictionary<ListViewItem, float> sel = new Dictionary<ListViewItem, float>();
        readonly Dictionary<ListViewItem, float> flash = new Dictionary<ListViewItem, float>();
        readonly Dictionary<ListViewItem, Color> flashColor = new Dictionary<ListViewItem, Color>();
        readonly Dictionary<ListViewItem, float> fade = new Dictionary<ListViewItem, float>();
        ListViewItem hoverItem;
        bool fitting;

        internal const TextFormatFlags CellFlags =
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;

        [DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        static extern bool InvalidateRect(IntPtr hwnd, IntPtr rect, bool erase);

        public ThemedListView()
        {
            OwnerDraw = true;
            View = View.Details;
            FullRowSelect = true;
            HideSelection = false;
            MultiSelect = true;
            BorderStyle = BorderStyle.None;
            HeaderStyle = ColumnHeaderStyle.Clickable;
            DoubleBuffered = true;
            Font = Theme.UiFont;
            // Row height comes from the small image list; icons are drawn by hand.
            SmallImageList = new ImageList { ImageSize = new Size(1, Theme.S(30)) };
            ListViewItemSorter = new Sorter(this);
        }

        static int S(int v) { return Theme.S(v); }

        // ---------- its scroll bar ----------

        SlimBar bar;
        int BarRoom { get { return S(10); } }

        protected override void OnParentChanged(EventArgs e)
        {
            base.OnParentChanged(e);
            if (Parent == null || IsDisposed) return;
            if (bar == null) bar = new SlimBar(this);
            Parent.Controls.Add(bar);
            bar.BringToFront();
        }

        /// <summary>How many rows, the first one shown, how many fit, a row's height.</summary>
        void Rows(out int all, out int first, out int fit, out int height)
        {
            // While the list window is being made its rows are not in it yet: asked of the window, not of Items.
            all = SendMessage(Handle, 0x1004 /* LVM_GETITEMCOUNT */, IntPtr.Zero, IntPtr.Zero).ToInt32();
            first = SendMessage(Handle, 0x1027 /* LVM_GETTOPINDEX */, IntPtr.Zero, IntPtr.Zero).ToInt32();
            fit = Math.Max(1, SendMessage(Handle, 0x1028 /* LVM_GETCOUNTPERPAGE */, IntPtr.Zero, IntPtr.Zero).ToInt32());
            height = all > 0 && all == Items.Count ? Math.Max(1, Items[0].Bounds.Height) : 1;
        }

        /// <summary>The same slim bar as in the window's own lists: it stands where the rows are, and can be dragged.</summary>
        class SlimBar : SkinControl
        {
            readonly ThemedListView lv;
            readonly Tweened lit;
            /// <summary>How far down the rows are, 0 to 1. Not eased: the rows jump at once, and a thumb gliding after them fell behind the wheel.</summary>
            float at;
            int count, first, fit, height, dragY, dragFirst;
            bool dragging;

            public SlimBar(ThemedListView lv)
            {
                this.lv = lv;
                lit = new Tweened(Invalidate);
                SetStyle(ControlStyles.Selectable, false);
                Visible = false;
                lv.SizeChanged += (s, e) => Follow();
                lv.LocationChanged += (s, e) => Follow();
                lv.VisibleChanged += (s, e) => Follow();
            }

            public void Follow()
            {
                if (IsDisposed || lv.IsDisposed || !lv.IsHandleCreated || lv.Parent != Parent) return;
                int all, f, n, h;
                lv.Rows(out all, out f, out n, out h);
                int head = lv.HeaderBottom();
                bool show = lv.Visible && all > n;
                if (!show) { if (Visible) Visible = false; count = all; return; }
                var r = new Rectangle(lv.Right - S(8), lv.Top + head + S(2), S(8), Math.Max(1, lv.Height - head - S(4)));
                if (Bounds != r) Bounds = r;
                bool other = all != count || n != fit;
                if (!other && f == first && Visible) return;
                count = all; first = f; fit = n; height = h;
                at = all > n ? Math.Min(1, f / (float)(all - n)) : 0;
                if (!Visible) { Visible = true; BringToFront(); }
                Invalidate();
            }

            int Thumb { get { return Math.Max(S(32), (int)(Height * (float)fit / Math.Max(1, count))); } }

            protected override void OnPaint(PaintEventArgs e)
            {
                var p = Theme.Current;
                var g = e.Graphics;
                g.Clear(p.Surface);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float w = S(4) + S(2) * lit.Value;
                Theme.FillRound(g, Anim.Blend(p.Border, p.TextDim, lit.Value * 0.7f), new RectangleF(Width - S(1) - w, (Height - Thumb) * at, w, Thumb), w / 2);
            }

            protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); lit.To(1, 120); }
            protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (!dragging) lit.To(0, 200); }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button != MouseButtons.Left) return;
                float top = (Height - Thumb) * at;
                // Beside the thumb: it comes under the pointer first.
                if (e.Y < top || e.Y > top + Thumb) GoTo((int)Math.Round((e.Y - Thumb / 2f) / Math.Max(1, Height - Thumb) * (count - fit)));
                dragging = true;
                dragY = e.Y;
                dragFirst = first;
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if (dragging) GoTo(dragFirst + (int)Math.Round((e.Y - dragY) / (float)Math.Max(1, Height - Thumb) * (count - fit)));
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                base.OnMouseUp(e);
                dragging = false;
                if (!ClientRectangle.Contains(e.Location)) lit.To(0, 200);
            }

            /// <summary>A dialog came up in the middle of a drag: there will be no button-up.</summary>
            protected override void OnMouseCaptureChanged(EventArgs e)
            {
                base.OnMouseCaptureChanged(e);
                if (!dragging || Capture) return;
                dragging = false;
                lit.To(0, 200);
            }

            protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); Wheel(e.Delta); }

            /// <summary>What the wheel has turned that is not a whole row yet (a touchpad sends it in small parts).</summary>
            float turned;

            /// <summary>Windows itself does not listen to the wheel in a list without a bar of its own.</summary>
            public void Wheel(int delta)
            {
                Follow();
                if (dragging || count <= fit) { turned = 0; return; }
                int lines = SystemInformation.MouseWheelScrollLines;
                if (lines < 0 || lines > fit) lines = fit;   // (set to turn whole pages)
                if (Math.Sign(delta) != Math.Sign(turned)) turned = 0;
                turned += delta / 120f * lines;
                int rows = (int)turned;
                turned -= rows;
                if (rows != 0) GoTo(first - rows);
            }

            void GoTo(int row)
            {
                row = Math.Max(0, Math.Min(count - fit, row));
                if (row == first) return;
                // All rows in one picture: Windows moves the old ones first and draws the new ones later, and the gap was
                // seen.
                lv.Unseen(() => SendMessage(lv.Handle, 0x1014 /* LVM_SCROLL */, IntPtr.Zero, (IntPtr)((row - first) * height)));
                lv.Invalidate(false);
                lv.Update();
                Follow();
                // In the same frame as the rows: while the wheel turns, painting would wait for a pause.
                Update();
            }
        }

        /// <summary>While the list counts as not shown, Windows paints nothing of it on the way (WM_SETREDRAW paints twice). The caller has it drawn afterwards.</summary>
        void Unseen(Action act)
        {
            const int Style = -16, Shown = 0x10000000;
            int style = GetWindowLongW(Handle, Style);
            try
            {
                if ((style & Shown) != 0) SetWindowLongW(Handle, Style, style & ~Shown);
                act();
            }
            finally
            {
                if ((style & Shown) != 0) SetWindowLongW(Handle, Style, GetWindowLongW(Handle, Style) | Shown);
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            IntPtr header = SendMessage(Handle, 0x101F /* LVM_GETHEADER */, IntPtr.Zero, IntPtr.Zero);
            if (header != IntPtr.Zero) headerFiller = new HeaderFiller(header);
            ApplyTheme();
            FitLastColumn();
            UpdateSkeleton();
        }

        /// <summary>While true and empty, shimmering placeholder rows stand in for the items.</summary>
        public bool Loading
        {
            get { return loading; }
            set
            {
                // Always re-checked: items may have arrived since the last call.
                loading = value;
                UpdateSkeleton();
            }
        }

        void UpdateSkeleton()
        {
            bool show = loading && Items.Count == 0 && IsHandleCreated;
            if (show && skeleton == null)
            {
                skeleton = new SkeletonRows(this);
                Controls.Add(skeleton);
            }
            if (skeleton == null) return;
            if (show)
            {
                PlaceSkeleton();
                skeleton.Visible = true;
                // Not gated on Visible: pages load while hidden and must shimmer once opened (Run paints only when shown).
                Shimmer.Run(skeleton, skeleton, () => !skeleton.IsDisposed && loading && Items.Count == 0);
            }
            else skeleton.Visible = false;
        }

        void PlaceSkeleton()
        {
            int top = HeaderBottom();
            skeleton.SetBounds(0, top, ClientSize.Width, Math.Max(0, ClientSize.Height - top));
        }

        /// <summary>Placeholder rows that follow the list's columns.</summary>
        class SkeletonRows : Control
        {
            readonly ThemedListView lv;

            public SkeletonRows(ThemedListView lv)
            {
                this.lv = lv;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
                SetStyle(ControlStyles.Selectable, false);
                Visible = false;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var p = Theme.Current;
                var g = e.Graphics;
                g.Clear(p.Surface);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                int rowH = lv.SmallImageList != null ? lv.SmallImageList.ImageSize.Height + S(1) : S(31);
                using (var b = Shimmer.Make(Width, p.Surface))
                {
                    for (int row = 0, y = 0; y < Height; row++, y += rowH)
                    {
                        float cy = y + rowH / 2f;
                        int x0 = 0;
                        for (int c = 0; c < lv.Columns.Count; c++)
                        {
                            int cw = lv.Columns[c].Width;
                            int x = x0 + S(12);
                            if (c == 0)
                            {
                                if (lv.CheckBoxesEx)
                                {
                                    Shimmer.Tile(g, b, new RectangleF(x, cy - S(8), S(16), S(16)), S(4));
                                    x += S(28);
                                }
                                if (lv.IconColumn)
                                {
                                    Shimmer.Tile(g, b, new RectangleF(x, cy - S(8), S(16), S(16)), S(4));
                                    x += S(26);
                                }
                            }
                            float room = x0 + cw - S(14) - x;
                            float len = room * (c == 0 ? 0.45f + 0.4f * Shimmer.Vary(row, c) : 0.3f + 0.45f * Shimmer.Vary(row, c));
                            if (len > S(8)) Shimmer.Bar(g, b, new RectangleF(x, cy - S(5), len, S(10)));
                            x0 += cw;
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Paints the header strip to the right of the last column, which the system would leave
        /// in its own (light) colour, also in snapshots taken for transitions.
        /// </summary>
        class HeaderFiller : NativeWindow
        {
            [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, ref RECT r);
            [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
            [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr hwnd, out RECT r);

            public HeaderFiller(IntPtr header) { AssignHandle(header); }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == 0x0014 /* WM_ERASEBKGND */)
                {
                    using (var g = Graphics.FromHdc(m.WParam)) Fill(g, 0);
                    m.Result = (IntPtr)1;
                    return;
                }
                base.WndProc(ref m);
                if (m.Msg == 0x000F /* WM_PAINT */)
                {
                    using (var g = Graphics.FromHwnd(Handle)) Fill(g, LastRight());
                }
                else if (m.Msg == 0x0318 /* WM_PRINTCLIENT */)
                {
                    using (var g = Graphics.FromHdc(m.WParam)) Fill(g, LastRight());
                }
            }

            int LastRight()
            {
                int n = SendMessage(Handle, 0x1200 /* HDM_GETITEMCOUNT */, IntPtr.Zero, IntPtr.Zero).ToInt32();
                if (n <= 0) return 0;
                var r = new RECT();
                SendMessage(Handle, 0x1207 /* HDM_GETITEMRECT */, (IntPtr)(n - 1), ref r);
                return r.Right;
            }

            void Fill(Graphics g, int from)
            {
                RECT rc;
                if (!GetClientRect(Handle, out rc) || rc.Right <= from) return;
                var p = Theme.Current;
                using (var b = new SolidBrush(p.Surface)) g.FillRectangle(b, from, 0, rc.Right - from, rc.Bottom);
                using (var pen = new Pen(p.Border)) g.DrawLine(pen, from, rc.Bottom - 1, rc.Right, rc.Bottom - 1);
            }
        }

        public void ApplyTheme()
        {
            var p = Theme.Current;
            BackColor = p.Surface;
            ForeColor = p.Text;
            if (!IsHandleCreated) return;
            // Dark scrollbars on Windows 10 1809+; the regular Explorer look otherwise.
            Native.SetWindowTheme(Handle, p.IsDark ? "DarkMode_Explorer" : "Explorer", null);
            IntPtr header = SendMessage(Handle, 0x101F /* LVM_GETHEADER */, IntPtr.Zero, IntPtr.Zero);
            if (header != IntPtr.Zero) InvalidateRect(header, IntPtr.Zero, true);
            Invalidate();
        }

        /// <summary>Stretches the last column so the header has no unpainted gap on the right.</summary>
        public void FitLastColumn()
        {
            if (fitting || Columns.Count == 0 || !IsHandleCreated) return;
            fitting = true;
            try
            {
                if (ColumnWeights != null && ColumnWeights.Length == Columns.Count)
                {
                    int n = Columns.Count, avail = ClientSize.Width - 1 - BarRoom;
                    var mins = new int[n];
                    var ws = new int[n];
                    int total = 0;
                    for (int i = 0; i < n; i++)
                    {
                        if (i == HiddenColumn) continue;
                        mins[i] = S(ColumnMins != null && ColumnMins.Length == n ? ColumnMins[i] : 50);
                        ws[i] = Math.Max(mins[i], (int)(avail * ColumnWeights[i]));
                        total += ws[i];
                    }
                    // Minimums pushed the sum past the width: take it back from the columns that have room.
                    int over = total - avail, slack = 0;
                    for (int i = 0; i < n; i++) slack += ws[i] - mins[i];
                    if (over > 0 && slack > 0)
                        for (int i = 0; i < n; i++)
                            ws[i] -= (int)Math.Ceiling(over * (ws[i] - mins[i]) / (double)slack);
                    // The last column takes the rounding remainder, so the header ends at the edge.
                    int used = 0;
                    for (int i = 0; i < n - 1; i++) used += ws[i];
                    ws[n - 1] = Math.Max(mins[n - 1], avail - used);
                    Share(ws);
                    var had = new int[n];
                    for (int i = 0; i < n; i++) had[i] = Columns[i].Width;
                    if (had.SequenceEqual(ws)) return;
                    // The narrowing ones first: a moment wider than the list, and Windows keeps a scroll bar nobody needs.
                    // (Drawn once, not after every column.)
                    Unseen(() =>
                    {
                        for (int i = 0; i < n; i++) if (had[i] > ws[i]) Columns[i].Width = ws[i];
                        for (int i = 0; i < n; i++) if (had[i] < ws[i]) Columns[i].Width = ws[i];
                    });
                    Invalidate(true);
                    return;
                }
                int sum = 0;
                for (int i = 0; i < Columns.Count - 1; i++) sum += Columns[i].Width;
                int w = Math.Max(S(140), ClientSize.Width - sum - 1 - BarRoom);
                var last = Columns[Columns.Count - 1];
                if (last.Width != w) last.Width = w;
            }
            finally { fitting = false; }
        }

        /// <summary>How wide each column has to be to show every row whole; null until the rows are in.</summary>
        int[] needs;

        /// <summary>The rows are new: measures them, and gives the room some columns do not use to those that need it.</summary>
        public void Refit()
        {
            int n = Columns.Count;
            needs = Items.Count == 0 ? null : new int[n];
            if (needs != null)
            {
                var known = new Dictionary<string, int>();
                const TextFormatFlags Whole = CellFlags & ~TextFormatFlags.EndEllipsis;
                for (int c = 0; c < n; c++) needs[c] = S(12) + TextDraw.MeasureText(Columns[c].Text, Theme.UiBold, Size.Empty, Whole).Width + S(24);
                foreach (ListViewItem it in Items)
                    for (int c = 0; c < Math.Min(n, it.SubItems.Count); c++)
                    {
                        string text = it.SubItems[c].Text;
                        if (string.IsNullOrEmpty(text)) continue;
                        int w;
                        if (!known.TryGetValue(text, out w)) known[text] = w = TextDraw.MeasureText(text, Font, Size.Empty, Whole).Width;
                        needs[c] = Math.Max(needs[c], TextStart(it, c) + w + S(8) + 2);
                    }
            }
            FitLastColumn();
            FitRows();
        }

        /// <summary>From the left edge of a cell to its text: the check box, the icon and the dot stand before it.</summary>
        int TextStart(ListViewItem it, int column)
        {
            int x = S(12);
            if (column == 0 && CheckBoxesEx) x += S(28);
            if (column == 0 && IconColumn) x += S(26);
            var info = it.Tag as IRowInfo;
            if (column == DotColumn && info != null && info.Dot > 0) x += S(16);
            return x;
        }

        /// <summary>Room that a column does not use goes to those whose texts are cut, the least cut ones first.</summary>
        void Share(int[] ws)
        {
            if (needs == null || needs.Length != ws.Length) return;
            var cut = Enumerable.Range(0, ws.Length).Where(i => i != HiddenColumn && needs[i] > ws[i]).OrderBy(i => needs[i] - ws[i]).ToList();
            int spare = Enumerable.Range(0, ws.Length).Where(i => i != HiddenColumn).Sum(i => Math.Max(0, ws[i] - needs[i])), given = 0;
            if (cut.Count == 0 || spare == 0) return;
            var free = Enumerable.Range(0, ws.Length).Select(i => i == HiddenColumn ? 0 : Math.Max(0, ws[i] - needs[i])).ToArray();
            foreach (int i in cut)
            {
                int more = Math.Min(needs[i] - ws[i], spare - given);
                ws[i] += more;
                given += more;
            }
            // Taken from each in proportion to what it has over; the last pixels from whoever still has any.
            int left = given;
            for (int i = 0; i < ws.Length; i++)
            {
                int less = Math.Min(left, (int)((long)given * free[i] / spare));
                ws[i] -= less; free[i] -= less; left -= less;
            }
            for (int i = 0; i < ws.Length && left > 0; i++)
            {
                int less = Math.Min(left, free[i]);
                ws[i] -= less; left -= less;
            }
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            if (needs != null) Refit();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            FitLastColumn();
            FitRows();
            if (skeleton != null && skeleton.Visible) PlaceSkeleton();
        }
        protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); FitLastColumn(); }

        protected override void OnColumnWidthChanged(ColumnWidthChangedEventArgs e)
        {
            base.OnColumnWidthChanged(e);
            if (e.ColumnIndex != Columns.Count - 1) FitLastColumn();
        }

        protected override void OnColumnClick(ColumnClickEventArgs e)
        {
            base.OnColumnClick(e);
            if (!SortEnabled) return;
            Transition.CrossFade(this, () =>
            {
                if (e.Column == SortColumn) SortDesc = !SortDesc;
                else { SortColumn = e.Column; SortDesc = Numeric.Length > e.Column && Numeric[e.Column]; }
                Sort();
            }, 180);
        }

        // ---------- animated states ----------

        void InvalidateRow(ListViewItem it)
        {
            if (it.ListView != this) return;
            try
            {
                var b = it.Bounds;
                Invalidate(new Rectangle(0, b.Y, ClientSize.Width, b.Height));
            }
            catch { }
        }

        void Animate(Dictionary<ListViewItem, float> map, ListViewItem it, string tag, float target, int ms)
        {
            float from;
            if (!map.TryGetValue(it, out from)) from = tag == "s" ? (it.Selected ? 0 : 1) : 0;
            Anim.Run(Tuple.Create(this, it, tag), ms, t =>
            {
                float v = from + (target - from) * t;
                if (t >= 1) map.Remove(it); else map[it] = v;
                InvalidateRow(it);
            });
        }

        /// <summary>Sets a row's check state with the tick animation.</summary>
        public void SetChecked(ListViewItem it, bool value)
        {
            var cr = it.Tag as ICheckRow;
            if (cr == null || !cr.Checkable || cr.Checked == value) return;
            cr.Checked = value;
            if (it == FocusedItem && Focused) Say(it.Text + ": " + (value ? L.T("отмечено", "checked") : L.T("не отмечено", "not checked")));
            float from;
            if (!chk.TryGetValue(it, out from)) from = value ? 0 : 1;
            float to = value ? 1 : 0;
            Anim.Run(Tuple.Create(this, it, "c"), value ? 260 : 160, t =>
            {
                if (t >= 1) chk.Remove(it); else chk[it] = from + (to - from) * t;
                InvalidateRow(it);
            });
        }

        /// <summary>The ticks are painted: a screen reader is told of them in words.</summary>
        void Say(string text)
        {
            try
            {
                AccessibilityObject.RaiseAutomationNotification(System.Windows.Forms.Automation.AutomationNotificationKind.ActionCompleted,
                    System.Windows.Forms.Automation.AutomationNotificationProcessing.MostRecent, text);
            }
            catch { }
        }

        public void SetAllChecked(bool value)
        {
            foreach (ListViewItem it in Items) SetChecked(it, value);
            if (CheckChanged != null) CheckChanged(this, EventArgs.Empty);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (!CheckBoxesEx || e.Button != MouseButtons.Left || (ModifierKeys & (Keys.Shift | Keys.Control)) != 0) return;
            var it = GetItemAt(e.X, e.Y);
            var cr = it != null ? it.Tag as ICheckRow : null;
            if (cr == null || !cr.Checkable) return;
            SetChecked(it, !cr.Checked);
            if (CheckChanged != null) CheckChanged(this, EventArgs.Empty);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (!CheckBoxesEx) return;
            if (e.KeyCode == Keys.Space)
            {
                var rows = new List<ListViewItem>();
                foreach (ListViewItem it in SelectedItems) rows.Add(it);
                bool allOn = rows.TrueForAll(r => { var c = r.Tag as ICheckRow; return c == null || !c.Checkable || c.Checked; });
                foreach (var it in rows) SetChecked(it, !allOn);
                if (CheckChanged != null) CheckChanged(this, EventArgs.Empty);
                e.Handled = e.SuppressKeyPress = true;
            }
            else if (e.KeyCode == Keys.A && e.Control)
            {
                bool allOn = true;
                foreach (ListViewItem it in Items) { var c = it.Tag as ICheckRow; if (c != null && c.Checkable && !c.Checked) allOn = false; }
                SetAllChecked(!allOn);
                e.Handled = e.SuppressKeyPress = true;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            SetHover(GetItemAt(e.X, e.Y));
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            SetHover(null);
        }

        void SetHover(ListViewItem it)
        {
            if (it == hoverItem) return;
            var old = hoverItem;
            hoverItem = it;
            if (old != null) AnimateHover(old, 0, 240);
            if (it != null) AnimateHover(it, 1, 110);
        }

        void AnimateHover(ListViewItem it, float target, int ms)
        {
            float from;
            hover.TryGetValue(it, out from);
            Anim.Run(Tuple.Create(this, it, "h"), ms, t =>
            {
                float v = from + (target - from) * t;
                if (v <= 0.001f) hover.Remove(it); else hover[it] = v;
                InvalidateRow(it);
            });
        }

        protected override void OnItemSelectionChanged(ListViewItemSelectionChangedEventArgs e)
        {
            base.OnItemSelectionChanged(e);
            // Range selections (Shift+click) change many rows at once: animating each would only cost frames.
            if (sel.Count > 24) return;
            Animate(sel, e.Item, "s", e.IsSelected ? 1 : 0, e.IsSelected ? 140 : 220);
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        /// <summary>Briefly tints rows to confirm an action on them.</summary>
        public void Flash(IEnumerable<ListViewItem> items, Color color)
        {
            foreach (var row in items)
            {
                var it = row;
                flashColor[it] = color;
                Anim.Run(Tuple.Create(this, it, "f"), 1100, t =>
                {
                    if (t >= 1) { flash.Remove(it); flashColor.Remove(it); }
                    else flash[it] = 1 - t;
                    InvalidateRow(it);
                }, null, t => t >= 1 ? 1 : Anim.SineInOut(t));   // eases out at the end too (t² snapped off)
            }
        }

        /// <summary>Fades rows out, then removes them with a short cross-fade so the rest settles smoothly.</summary>
        public void FadeOutAndRemove(List<ListViewItem> items, Action done)
        {
            if (items.Count == 0) { if (done != null) done(); return; }
            Anim.Run(new object(), 250, t =>
            {
                foreach (var it in items) { fade[it] = t; InvalidateRow(it); }
            }, () =>
            {
                Transition.CrossFade(this, () =>
                {
                    BeginUpdate();
                    foreach (var it in items)
                    {
                        fade.Remove(it);
                        hover.Remove(it);
                        sel.Remove(it);
                        if (it == hoverItem) hoverItem = null;
                        if (it.ListView == this) Items.Remove(it);
                    }
                    EndUpdate();
                    FitRows();
                    FitLastColumn();
                }, 200);
                if (done != null) done();
            });
        }

        /// <summary>Clears per-row animation state before the list is repopulated.</summary>
        public void ResetRowStates()
        {
            hover.Clear();
            sel.Clear();
            flash.Clear();
            flashColor.Clear();
            fade.Clear();
            chk.Clear();
            hoverItem = null;
        }

        // ---------- drawing ----------

        Color RowBack(ListViewItem it)
        {
            var p = Theme.Current;
            Color bg = p.Surface;
            float h;
            if (hover.TryGetValue(it, out h)) bg = Anim.Blend(bg, p.Hover, h * 0.85f);
            float s;
            if (!sel.TryGetValue(it, out s)) s = it.Selected ? 1 : 0;
            if (s > 0) bg = Anim.Blend(bg, Focused ? p.Selected : p.SelectedInactive, s);
            float f;
            if (flash.TryGetValue(it, out f)) bg = Anim.Blend(bg, flashColor[it], f * 0.35f);
            float d;
            if (fade.TryGetValue(it, out d)) bg = Anim.Blend(bg, p.Surface, d);
            return bg;
        }

        protected override void OnDrawColumnHeader(DrawListViewColumnHeaderEventArgs e)
        {
            var p = Theme.Current;
            var g = e.Graphics;
            var r = e.Bounds;
            if (r.Width <= 1) return;
            using (var b = new SolidBrush(p.Surface)) g.FillRectangle(b, r);
            bool sorted = SortEnabled && e.ColumnIndex == SortColumn;
            TextDraw.DrawText(g, e.Header.Text, Theme.UiBold,
                new Rectangle(r.X + S(12), r.Y, r.Width - S(36), r.Height), sorted ? p.Text : p.TextDim, p.Surface, CellFlags);
            if (sorted) Signs.Draw(g, SortDesc ? "@down" : "@up", new RectangleF(r.Right - S(24), r.Y, S(16), r.Height), S(Signs.Small), p.Accent);
            using (var pen = new Pen(p.Border))
            {
                g.DrawLine(pen, r.Left, r.Bottom - 1, r.Right, r.Bottom - 1);
            }
        }

        /// <summary>
        /// The whole row is drawn here in one pass: shapes and icons with GDI+, then every cell's
        /// text through one device context. Drawing per cell (OnDrawSubItem + TextRenderer) cost
        /// about 2 ms a row, which made page transitions and scrolling hitch.
        /// </summary>
        protected override void OnDrawItem(DrawListViewItemEventArgs e)
        {
            DrawRow(e.Graphics, IntPtr.Zero, e.Item, e.Bounds);
        }

        [StructLayout(LayoutKind.Sequential)]
        struct NMHDR
        {
            public IntPtr hwndFrom, idFrom;
            public int code;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct NMCUSTOMDRAW
        {
            public NMHDR hdr;   // a nested struct keeps the native padding after 'code' on 64-bit
            public int dwDrawStage;
            public IntPtr hdc;
            public RECT rc;
            public IntPtr dwItemSpec;
            public int uItemState;
            public IntPtr lItemlParam;
        }

        /// <summary>
        /// Custom draw handled here rather than by WinForms: WinForms asks for every cell separately
        /// and wraps each call in new objects, which cost as much as the drawing itself. Here each row
        /// is drawn once and the list is told to skip its own drawing and the per-cell callbacks.
        /// </summary>
        bool CustomDraw(ref Message m)
        {
            var nm = (NMCUSTOMDRAW)Marshal.PtrToStructure(m.LParam, typeof(NMCUSTOMDRAW));
            if (nm.hdr.code != -12 /* NM_CUSTOMDRAW */ || nm.hdr.hwndFrom != Handle) return false;
            if (nm.dwDrawStage == 0x1 /* CDDS_PREPAINT */)
            {
                m.Result = (IntPtr)0x20; // CDRF_NOTIFYITEMDRAW
                return true;
            }
            if (nm.dwDrawStage != 0x10001 /* CDDS_ITEMPREPAINT */) return false;
            int index = nm.dwItemSpec.ToInt32();
            if (index < 0 || index >= Items.Count) return false;
            var it = Items[index];
            var b = it.Bounds;
            int w = Math.Max(1, ClientSize.Width), h = Math.Max(1, b.Height);
            if (rowBuf == null || rowBuf.Width != w || rowBuf.Height != h)
            {
                if (rowBuf != null) rowBuf.Dispose();
                rowBuf = new RowBuffer(w, h);
            }
            // Less than half of the row fits below: only specks of its icon and letters would show.
            if (ClientSize.Height - b.Y < h / 2)
            {
                rowBuf.G.Clear(Theme.Current.Surface);
                rowBuf.G.Flush(FlushIntention.Sync);
            }
            else DrawRow(rowBuf.G, rowBuf.Dc, it, new Rectangle(b.X, 0, b.Width, h));
            GdiBitmap.BitBlt(nm.hdc, 0, b.Y, w, h, rowBuf.Dc, 0, 0, GdiBitmap.SRCCOPY);
            m.Result = (IntPtr)0x4; // CDRF_SKIPDEFAULT
            return true;
        }

        RowBuffer rowBuf;

        /// <summary>Draws the row at a point into nothing, for <see cref="FullText"/>.</summary>
        internal void Look(Point at)
        {
            var it = GetItemAt(at.X, at.Y);
            if (it == null) return;
            using (var b = new Bitmap(1, 1))
            using (var g = Graphics.FromImage(b))
                DrawRow(g, IntPtr.Zero, it, it.Bounds);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && rowBuf != null)
            {
                rowBuf.Dispose();
                rowBuf = null;
            }
            base.Dispose(disposing);
        }

        [DllImport("gdi32.dll")] static extern bool GdiFlush();

        /// <summary>
        /// One row's pixels in memory, reachable both by GDI+ (shapes, icons) and by GDI (text):
        /// GDI+ drawing straight onto a window DC has to read the screen back for every shape.
        /// </summary>
        sealed class RowBuffer : IDisposable
        {
            [StructLayout(LayoutKind.Sequential)]
            struct BITMAPINFOHEADER
            {
                public int biSize, biWidth, biHeight;
                public short biPlanes, biBitCount;
                public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
            }

            [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);
            [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hdc);
            [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
            [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
            [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);

            public readonly int Width, Height;
            public readonly IntPtr Dc;
            public readonly Graphics G;
            readonly IntPtr dib, old;
            readonly Bitmap bmp;

            public RowBuffer(int w, int h)
            {
                var bi = new BITMAPINFOHEADER { biSize = 40, biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
                IntPtr bits;
                dib = CreateDIBSection(IntPtr.Zero, ref bi, 0, out bits, IntPtr.Zero, 0);
                if (dib == IntPtr.Zero) throw new OutOfMemoryException();
                Dc = CreateCompatibleDC(IntPtr.Zero);
                old = SelectObject(Dc, dib);
                bmp = new Bitmap(w, h, w * 4, PixelFormat.Format32bppRgb, bits);
                G = Graphics.FromImage(bmp);
                Width = w;
                Height = h;
            }

            public void Dispose()
            {
                G.Dispose();
                bmp.Dispose();
                SelectObject(Dc, old);
                DeleteDC(Dc);
                DeleteObject(dib);
            }
        }

        /// <summary>Draws a row; text goes to textDc when the caller has one for the same pixels.</summary>
        void DrawRow(Graphics g, IntPtr textDc, ListViewItem it, Rectangle bounds)
        {
            var p = Theme.Current;
            var info = it.Tag as IRowInfo;
            Color bg = RowBack(it);
            var r = new Rectangle(0, bounds.Y, Math.Max(ClientSize.Width, bounds.Right), bounds.Height);
            using (var b = new SolidBrush(bg)) g.FillRectangle(b, r);

            float s;
            if (!sel.TryGetValue(it, out s)) s = it.Selected ? 1 : 0;
            if (s > 0.01f)
            {
                // Accent bar on the left grows with the selection animation.
                int barH = (int)((r.Height - S(12)) * s);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Theme.FillRound(g, Anim.Blend(bg, p.Accent, s), new RectangleF(S(2), r.Y + (r.Height - barH) / 2f, S(3), barH), S(1));
                g.SmoothingMode = SmoothingMode.None;
            }
            // The keyboard is on a row that is not selected (Tab into the list, Ctrl and an arrow).
            if (!it.Selected && it.Focused && Focused && ShowFocusCues)
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var path = Theme.RoundRect(new RectangleF(S(2), r.Y + S(2), ClientSize.Width - S(4), r.Height - S(4)), S(6)))
                using (var pen = new Pen(p.Text, 1.5f)) g.DrawPath(pen, path);
                g.SmoothingMode = SmoothingMode.None;
            }

            float fd;
            fade.TryGetValue(it, out fd);
            int n = Math.Min(Columns.Count, it.SubItems.Count);
            // (Each width is asked of Windows: once, not for every use.)
            int[] textX = new int[n], width = new int[n];
            for (int c = 0; c < n; c++) width[c] = Columns[c].Width;
            int left = bounds.Left;
            for (int c = 0; c < n; c++)
            {
                textX[c] = DrawCellParts(g, it, info, c, left, r.Y, r.Height, bg, fd);
                left += width[c];
            }

            if (textDc != IntPtr.Zero) g.Flush(FlushIntention.Sync);
            IntPtr hdc = textDc != IntPtr.Zero ? textDc : g.GetHdc();
            try
            {
                left = bounds.Left;
                for (int c = 0; c < n; c++)
                {
                    int right = left + width[c];
                    Color fg = c == 0 ? p.Text : Anim.Blend(p.Text, p.TextDim, 0.35f);
                    if (info != null && info.RowKind == RowKind.Dim) fg = p.TextDim;
                    else if (info != null && info.RowKind == RowKind.Danger) fg = p.Danger;
                    if (fd > 0) fg = Anim.Blend(fg, bg, fd);
                    var font = info != null && info.RowKind == RowKind.Header && c == 0 ? Theme.UiBold : Font;
                    GdiText.Draw(hdc, it.SubItems[c].Text, font, new Rectangle(textX[c], r.Y, Math.Max(0, right - textX[c] - S(8)), r.Height), fg);
                    left = right;
                }
            }
            finally
            {
                if (textDc == IntPtr.Zero) g.ReleaseHdc(hdc);
                else GdiFlush();
            }
        }

        /// <summary>Check box, icon and status dot of one cell; returns where its text starts.</summary>
        int DrawCellParts(Graphics g, ListViewItem it, IRowInfo info, int column, int cellX, int y, int h, Color bg, float fd)
        {
            var p = Theme.Current;
            int x = cellX + S(12);
            if (column == 0)
            {
                var cr = it.Tag as ICheckRow;
                if (CheckBoxesEx && cr != null && cr.Checkable)
                {
                    float hv;
                    hover.TryGetValue(it, out hv);
                    float cv;
                    if (!chk.TryGetValue(it, out cv)) cv = cr.Checked ? 1 : 0;
                    CheckMark.Draw(g, new RectangleF(x, y + (h - S(16)) / 2f, S(16), S(16)), cv, false, hv, true, bg);
                    x += S(16) + S(12);
                }
                else if (CheckBoxesEx) x += S(16) + S(12);
                if (IconColumn && (info == null || info.RowKind != RowKind.Header))
                {
                    DrawIcon(g, info, new Rectangle(x, y + (h - S(16)) / 2, S(16), S(16)), bg, fd);
                    x += S(16) + S(10);
                }
            }
            if (column == DotColumn && info != null && info.Dot > 0)
            {
                Color dc = info.Dot == 1 ? p.Success : (info.Dot == 2 ? p.TextDim : (info.Dot == 4 ? p.Accent : (info.Dot == 5 ? p.Warning : p.Danger)));
                int d = S(8);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var b = new SolidBrush(Anim.Blend(dc, bg, fd)))
                    g.FillEllipse(b, x, y + (h - d) / 2f, d, d);
                g.SmoothingMode = SmoothingMode.None;
                x += d + S(8);
            }
            return x;
        }

        /// <summary>Cells are drawn whole by OnDrawItem.</summary>
        protected override void OnDrawSubItem(DrawListViewSubItemEventArgs e) { }

        /// <summary>Plain GDI text output: one selected font and colour per call, no per-call wrappers.</summary>
        static class GdiText
        {
            [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
            [DllImport("gdi32.dll")] static extern int SetTextColor(IntPtr hdc, int color);
            [DllImport("gdi32.dll")] static extern int SetBkMode(IntPtr hdc, int mode);
            [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int DrawTextW(IntPtr hdc, string text, int len, ref RECT r, uint flags);

            static readonly Dictionary<Font, IntPtr> fonts = new Dictionary<Font, IntPtr>();
            // DT_LEFT | DT_VCENTER | DT_SINGLELINE | DT_NOPREFIX | DT_END_ELLIPSIS
            public const uint CellFlags = 0x0 | 0x4 | 0x20 | 0x800 | 0x8000;

            public static void Draw(IntPtr hdc, string text, Font font, Rectangle r, Color c, uint flags = CellFlags)
            {
                if (string.IsNullOrEmpty(text) || r.Width <= 0) return;
                if (TextDraw.Looking != null) { TextDraw.Looking.See(text, font, r, ThemedListView.CellFlags); return; }
                if (TextDraw.Cut != null && TextDraw.IsCut(text, font, r, ThemedListView.CellFlags)) TextDraw.Cut(text);
                IntPtr hf;
                if (!fonts.TryGetValue(font, out hf)) fonts[font] = hf = font.ToHfont();
                IntPtr old = SelectObject(hdc, hf);
                SetTextColor(hdc, ColorTranslator.ToWin32(c));
                SetBkMode(hdc, 1 /* TRANSPARENT */);
                int lift = TextDraw.Lift(font, r.Height);
                var rc = new RECT { Left = r.Left, Top = r.Top - lift, Right = r.Right, Bottom = r.Bottom - lift };
                DrawTextW(hdc, text, text.Length, ref rc, flags);
                SelectObject(hdc, old);
            }
        }

        readonly Dictionary<Bitmap, Bitmap> scaledIcons = new Dictionary<Bitmap, Bitmap>();

        /// <summary>
        /// Icons are scaled once, in high quality, to the size they are drawn at (premultiplied, the
        /// fastest format to draw): rescaling every icon on every paint made long lists slow to paint.
        /// </summary>
        Bitmap Scaled(Bitmap src, int size)
        {
            Bitmap b;
            if (scaledIcons.TryGetValue(src, out b))
            {
                if (b.Width == size) return b;
                b.Dispose();   // the old zoom's copy
            }
            b = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(b))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(src, new Rectangle(0, 0, size, size));
            }
            scaledIcons[src] = b;
            return b;
        }

        void DrawIcon(Graphics g, IRowInfo info, Rectangle r, Color bg, float fadeOut)
        {
            var p = Theme.Current;
            var pictured = info as IIconRow;
            Bitmap own;
            if (Icons != null && pictured != null && pictured.IconPath != null && Icons.TryGetValue(pictured.IconPath, out own) && own != null)
            {
                var pic = Scaled(own, r.Width);
                if (fadeOut <= 0.01f) g.DrawImage(pic, r.X, r.Y, r.Width, r.Height);
                else
                    using (var ia = new ImageAttributes())
                    {
                        ia.SetColorMatrix(new ColorMatrix { Matrix33 = 1 - fadeOut });
                        g.DrawImage(pic, r, 0, 0, pic.Width, pic.Height, GraphicsUnit.Pixel, ia);
                    }
                return;
            }
            bool missing = info != null && info.RowKind == RowKind.Danger;
            Color c = Anim.Blend(missing ? p.Danger : p.TextDim, bg, fadeOut);
            string sign = missing ? "@warning" : info != null && info.Sign.Length > 0 ? info.Sign : DefaultGlyph;
            Signs.Draw(g, sign, r, r.Width, c);
        }

        [DllImport("user32.dll")] static extern int GetWindowLongW(IntPtr h, int index);
        [DllImport("user32.dll")] static extern int SetWindowLongW(IntPtr h, int index, int value);

        /// <summary>
        /// Columns that always fill the list need no scroll bar below; Windows shows one for a moment while the window
        /// grows and then keeps it. Only when even the narrowest columns do not fit is it left.
        /// </summary>
        void DropWideBar()
        {
            const int Style = -16, WideBar = 0x00100000, TallBar = 0x00200000;
            if (!IsHandleCreated) return;
            // The window's own bar beside the rows (SlimBar) takes the place of the system's wide one.
            int now = GetWindowLongW(Handle, Style);
            if (bar != null && (now & TallBar) != 0) SetWindowLongW(Handle, Style, now & ~TallBar);
            if (ColumnWeights == null || ColumnWeights.Length != Columns.Count) return;
            int style = GetWindowLongW(Handle, Style);
            if ((style & WideBar) == 0) return;
            int least = 0;
            for (int i = 0; i < Columns.Count; i++)
                if (i != HiddenColumn) least += S(ColumnMins != null && ColumnMins.Length == Columns.Count ? ColumnMins[i] : 50);
            if (least <= Width - BarRoom - 1) SetWindowLongW(Handle, Style, style & ~WideBar);
        }

        protected override void WndProc(ref Message m)
        {
            // Asked for a row, Windows first paints whatever of the list waits for it: that painting is a real one, with its texts.
            var looking = TextDraw.Looking;
            if (looking == null) { Process(ref m); return; }
            TextDraw.Looking = null;
            try { Process(ref m); }
            finally { TextDraw.Looking = looking; }
        }

        void Process(ref Message m)
        {
            if (m.Msg == 0x0083 /* WM_NCCALCSIZE */) DropWideBar();
            if (m.Msg == 0x204E /* WM_REFLECT | WM_NOTIFY */ && CustomDraw(ref m)) return;
            double t0 = Anim.FrameLog != null && (m.Msg == 0x000F || m.Msg == 0x0318) ? Anim.Now : 0;
            if (m.Msg == 0x020A /* WM_MOUSEWHEEL */ && bar != null)
            {
                bar.Wheel((short)((m.WParam.ToInt64() >> 16) & 0xFFFF));
                m.Result = IntPtr.Zero;
            }
            else base.WndProc(ref m);
            // Whatever moved the rows (the wheel, a key, a new list) ends in a repaint: the bar follows.
            if (bar != null && m.Msg == 0x000F) bar.Follow();
            // The rows moved under a resting pointer: the highlight stays with the pointer, not with the row.
            if ((m.Msg == 0x020A /* WM_MOUSEWHEEL */ || m.Msg == 0x0115 /* WM_VSCROLL */) && hoverItem != null)
            {
                var pt = PointToClient(Cursor.Position);
                SetHover(ClientRectangle.Contains(pt) ? GetItemAt(pt.X, pt.Y) : null);
            }
            if (t0 > 0)
            {
                Anim.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "P\t{0:F1}\t{1}\t{2} rows\t{3:F1} ms",
                    t0, m.Msg == 0x000F ? "paint" : "print", Items.Count, Anim.Now - t0));
            }
            // Below the last row the light theme draws column lines: cover them, and draw the empty
            // hint. WM_PRINTCLIENT too, so transition snapshots look the same as the screen.
            if ((m.Msg == 0x000F /* WM_PAINT */ || m.Msg == 0x0318 /* WM_PRINTCLIENT */) && (skeleton == null || !skeleton.Visible))
            {
                try
                {
                    int top = HeaderBottom();
                    if (Items.Count > 0) top = Math.Max(top, Items[Items.Count - 1].Bounds.Bottom);
                    if (top < ClientSize.Height)
                        using (var g = m.Msg == 0x000F ? CreateGraphics() : Graphics.FromHdc(m.WParam))
                        {
                            using (var b = new SolidBrush(Theme.Current.Surface))
                                g.FillRectangle(b, 0, top, ClientSize.Width, ClientSize.Height - top);
                            if (Items.Count == 0 && !string.IsNullOrEmpty(EmptyText)) DrawEmptyText(g);
                        }
                }
                catch { }
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct RECT { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")]
        static extern bool GetWindowRect(IntPtr hwnd, out RECT r);

        int HeaderBottom()
        {
            IntPtr header = SendMessage(Handle, 0x101F /* LVM_GETHEADER */, IntPtr.Zero, IntPtr.Zero);
            RECT r;
            if (header == IntPtr.Zero || !GetWindowRect(header, out r)) return 0;
            return r.Bottom - r.Top;
        }

        void DrawEmptyText(Graphics g)
        {
            var p = Theme.Current;
            // Upper third of the list: close enough to the header to read as "this list", not lost in the middle.
            int y = Math.Max(HeaderBottom() + S(28), (ClientSize.Height - S(120)) / 3);
            if (EmptyGlyph.Length > 0)
            {
                int gh = S(44);
                Signs.Draw(g, EmptyGlyph, new PointF(ClientSize.Width / 2f, y + gh / 2f), S(Signs.Empty), Anim.Blend(p.Surface, p.TextDim, 0.6f));
                y += gh + S(12);
            }
            TextDraw.DrawText(g, EmptyText, Font, new Rectangle(S(24), y, ClientSize.Width - S(48), S(60)),
                p.TextDim, p.Surface,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak);
        }

        class Sorter : IComparer
        {
            readonly ThemedListView lv;
            public Sorter(ThemedListView lv) { this.lv = lv; }

            public int Compare(object a, object b)
            {
                var x = (ListViewItem)a;
                var y = (ListViewItem)b;
                int c = lv.SortColumn;
                var kx = x.Tag as ISortable;
                var ky = y.Tag as ISortable;
                if (kx != null && ky != null)
                {
                    IComparable a1 = kx.SortKey(c), b1 = ky.SortKey(c);
                    if (a1 != null && b1 != null)
                    {
                        int rk = a1.CompareTo(b1);
                        return lv.SortDesc ? -rk : rk;
                    }
                }
                string sx = c < x.SubItems.Count ? x.SubItems[c].Text : "";
                string sy = c < y.SubItems.Count ? y.SubItems[c].Text : "";
                int r;
                if (c < lv.Numeric.Length && lv.Numeric[c])
                {
                    double dx, dy;
                    double.TryParse(sx, NumberStyles.Any, CultureInfo.CurrentCulture, out dx);
                    double.TryParse(sy, NumberStyles.Any, CultureInfo.CurrentCulture, out dy);
                    r = dx.CompareTo(dy);
                }
                else
                {
                    r = string.Compare(sx, sy, StringComparison.CurrentCultureIgnoreCase);
                }
                return lv.SortDesc ? -r : r;
            }
        }
    }
}
