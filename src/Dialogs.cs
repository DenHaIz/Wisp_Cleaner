using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace Wisp
{
    /// <summary>The sign of a dialog on a tinted square, as the signs in the lists have it.</summary>
    class SignTile : SkinControl
    {
        readonly string sign;
        readonly Color color;

        public SignTile(string sign, Color color)
        {
            this.sign = sign;
            this.color = color;
            SetStyle(ControlStyles.Selectable, false);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.FillRound(g, Signs.Tile(BackColor, color, 1), new RectangleF(0, 0, Width, Height), Theme.S(12));
            Signs.Draw(g, sign, new PointF(Width / 2f, Height / 2f), Width * 0.52f, color);
        }
    }

    /// <summary>Themed replacement for MessageBox that fades and slides in/out.</summary>
    class ThemedDialog : FadeForm
    {
        ThemedDialog(string title, string message, string okText, string okGlyph, string cancelText, string iconGlyph, Color iconColor, bool danger) : base(title)
        {
            var p = Theme.Current;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;

            int S16 = Theme.S(16), pad = Theme.S(24), iconBox = Theme.S(44);
            var icon = new SignTile(iconGlyph, iconColor) { BackColor = p.Bg, Size = new Size(iconBox, iconBox), Location = new Point(pad, pad - Theme.S(2)) };
            var msg = new SmoothLabel
            {
                Text = message,
                AutoSize = true,
                MaximumSize = new Size(Theme.S(460), 0),
                ForeColor = p.Text,
                BackColor = p.Bg,
                Location = new Point(pad + iconBox + S16, pad + Theme.S(4)),
                UseMnemonic = false,
            };
            Controls.Add(msg);
            Controls.Add(icon);

            var footer = new Panel { BackColor = p.Surface, Height = Theme.S(64), Dock = DockStyle.Bottom };
            footer.Paint += (s, e) =>
            {
                using (var pen = new Pen(Theme.Current.Border)) e.Graphics.DrawLine(pen, 0, 0, footer.Width, 0);
            };
            Controls.Add(footer);

            var ok = new FlatButton(okText, okGlyph, danger ? ButtonKind.Danger : ButtonKind.Primary);
            ok.Width = Math.Max(ok.PreferredWidth, Theme.S(110));
            ok.Click += (s, e) => Finish(DialogResult.OK);
            footer.Controls.Add(ok);
            FlatButton cancel = null;
            if (cancelText != null)
            {
                cancel = new FlatButton(cancelText, "");
                cancel.Width = Math.Max(cancel.PreferredWidth, Theme.S(110));
                cancel.Click += (s, e) => Finish(DialogResult.Cancel);
                footer.Controls.Add(cancel);
            }

            // A long message (a list of risky settings) scrolls inside the dialog instead of running off the screen.
            Size text = msg.PreferredSize;
            var screen = Screen.FromPoint(Control.MousePosition).WorkingArea;
            int maxText = Math.Max(Theme.S(160), screen.Height - footer.Height - pad * 2 - Theme.S(96));
            Control body = msg;
            if (text.Height > maxText)
            {
                var host = new Panel { AutoScroll = true, BackColor = p.Bg, Location = msg.Location, Size = new Size(text.Width + SystemInformation.VerticalScrollBarWidth + Theme.S(8), maxText) };
                host.HandleCreated += (s, e) => Native.SetWindowTheme(host.Handle, Theme.Current.IsDark ? "DarkMode_Explorer" : "Explorer", null);
                Controls.Remove(msg);
                msg.Location = Point.Empty;
                host.Controls.Add(msg);
                Controls.Add(host);
                body = host;
                text = host.Size;
                scroller = host;
                MouseWheel += (s, e) => ScrollBy(-e.Delta);
            }
            int contentW = body.Left + text.Width + pad;
            int contentH = Math.Max(icon.Bottom, body.Top + text.Height) + pad;
            ClientSize = new Size(Math.Max(contentW, Theme.S(400)), contentH + footer.Height);

            int bx = ClientSize.Width - pad;
            int by = (footer.Height - ok.Height) / 2;
            if (cancel != null)
            {
                cancel.Location = new Point(bx - cancel.Width, by);
                bx = cancel.Left - S16 / 2;
            }
            ok.Location = new Point(bx - ok.Width, by);
            // Enter does what has the focus: the safe answer when the question is a dangerous one.
            ok.TabIndex = 0;
            if (cancel != null) cancel.TabIndex = 1;
            footer.TabIndex = 0;
            first = danger && cancel != null ? cancel : ok;
            ActiveControl = first;
            AccessibleRole = AccessibleRole.Dialog;
            AccessibleDescription = message;
        }

        readonly FlatButton first;
        readonly Panel scroller;

        void ScrollBy(int d)
        {
            if (scroller != null) scroller.AutoScrollPosition = new Point(0, -scroller.AutoScrollPosition.Y + d);
        }

        protected override void OnShown(EventArgs e)
        {
            first.Focus();
            base.OnShown(e);
        }

        /// <summary>Up and Down read a long text on; they must not walk to the other button behind the reader's back.</summary>
        protected override bool ProcessCmdKey(ref Message msg, Keys key)
        {
            if (scroller != null && (key == Keys.Down || key == Keys.Up))
            {
                ScrollBy((key == Keys.Down ? 1 : -1) * Theme.S(48));
                return true;
            }
            return base.ProcessCmdKey(ref msg, key);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.PageDown || e.KeyCode == Keys.PageUp) ScrollBy((e.KeyCode == Keys.PageDown ? 1 : -1) * Theme.S(260));
        }

        public static bool Confirm(IWin32Window owner, string title, string message, string okText, string okGlyph, bool danger)
        {
            var p = Theme.Current;
            using (var d = new ThemedDialog(title, message, okText, okGlyph, L.T("Отмена", "Cancel"), "@warning", danger ? p.Danger : p.Warning, danger))
                return d.ShowDialog(owner) == DialogResult.OK;
        }

        public static void Info(IWin32Window owner, string title, string message, bool error)
        {
            var p = Theme.Current;
            using (var d = new ThemedDialog(title, message, "OK", "", null, error ? "@error" : "@info", error ? p.Danger : p.Accent, false))
            {
                if (owner == null) d.StartPosition = FormStartPosition.CenterScreen;
                d.ShowDialog(owner);
            }
        }
    }

    /// <summary>Context menu renderer that follows the current theme; the glyph is the item's Tag.</summary>
    class ThemedRenderer : ToolStripRenderer
    {
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            using (var b = new SolidBrush(Theme.Current.SurfaceAlt)) e.Graphics.FillRectangle(b, e.AffectedBounds);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            var r = new Rectangle(0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
            using (var pen = new Pen(Theme.Current.Border)) e.Graphics.DrawRectangle(pen, r);
        }

        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            var p = Theme.Current;
            var g = e.Graphics;
            var r = new Rectangle(Point.Empty, e.Item.Size);
            if (e.Item.Selected && e.Item.Enabled)
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Theme.FillRound(g, p.Hover, new RectangleF(Theme.S(4), 1, r.Width - Theme.S(8), r.Height - 2), Theme.S(4));
            }
            var glyph = e.Item.Tag as string;
            if (glyph != null)
            {
                Color c = !e.Item.Enabled ? Anim.Blend(p.TextDim, p.SurfaceAlt, 0.2f) : p.TextDim;
                Signs.Draw(g, glyph, new RectangleF(Theme.S(8), 0, Theme.S(20), r.Height), Theme.S(Signs.InText), c);
            }
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            var p = Theme.Current;
            TextDraw.DrawText(e.Graphics, e.Item.Text, e.Item.Font, new Rectangle(Theme.S(38), 0, e.Item.Width - Theme.S(44), e.Item.Height),
                !e.Item.Enabled ? Anim.Blend(p.TextDim, p.SurfaceAlt, 0.2f) : p.Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        }

        /// <summary>Gives a menu its look: row heights and the room for the icons (again after its texts, the zoom or the language changed).</summary>
        public static void Dress(ToolStripDropDownMenu menu)
        {
            if (!(menu.Renderer is ThemedRenderer))
            {
                menu.Renderer = new ThemedRenderer();
                menu.HandleCreated += (s, e) => Theme.RoundCorners(menu.Handle);
                if (menu.IsHandleCreated) Theme.RoundCorners(menu.Handle);
            }
            menu.ShowImageMargin = false;
            menu.Font = Theme.UiFont;
            menu.Padding = new Padding(0, Theme.S(6), 0, Theme.S(6));
            int w = 0;
            foreach (ToolStripItem i in menu.Items)
                if (i is ToolStripMenuItem) w = Math.Max(w, TextDraw.MeasureText(i.Text, Theme.UiFont, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width);
            foreach (ToolStripItem i in menu.Items)
            {
                i.AutoSize = false;
                i.Margin = Padding.Empty;
                i.Size = new Size(w + Theme.S(38 + 24), i is ToolStripMenuItem ? Theme.S(32) : Theme.S(11));
                var more = i as ToolStripMenuItem;
                if (more != null && more.HasDropDownItems) Dress((ToolStripDropDownMenu)more.DropDown);
            }
            // Its own reckoning of the width knows nothing of the sizes above and cut long names at a large scale.
            menu.AutoSize = false;
            menu.Size = new Size(w + Theme.S(38 + 24) + 2, menu.Padding.Vertical + 2 + menu.Items.Cast<ToolStripItem>().Where(i => i.Available).Sum(i => i.Height));
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            float k = Theme.S(4), cx = e.Item.Width - Theme.S(16), cy = e.Item.Height / 2f;
            var old = e.Graphics.SmoothingMode;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(Theme.Current.TextDim, Math.Max(1.4f, Theme.S(2) * 0.7f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                e.Graphics.DrawLines(pen, new[] { new PointF(cx - k / 2, cy - k), new PointF(cx + k / 2, cy), new PointF(cx - k / 2, cy + k) });
            e.Graphics.SmoothingMode = old;
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using (var pen = new Pen(Theme.Current.Border))
                e.Graphics.DrawLine(pen, Theme.S(8), y, e.Item.Width - Theme.S(8), y);
        }
    }
}
