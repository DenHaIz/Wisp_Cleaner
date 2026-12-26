using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Wisp
{
    /// <summary>A second window in the app's colours: it fades in and out, Escape closes it.</summary>
    class FadeForm : Form
    {
        /// <summary>arriving: on its way in (a wish to close it waits for that).</summary>
        bool closingDone, closing, arriving;
        DialogResult pending = DialogResult.Cancel;

        protected FadeForm(string title)
        {
            var p = Theme.Current;
            Text = title;
            Font = Theme.UiFont;
            BackColor = p.Bg;
            ForeColor = p.Text;
            ShowInTaskbar = false;
            MinimizeBox = false;
            Icon = Logo.AppIcon;
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.None;
            KeyPreview = true;
            Opacity = 0;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.ApplyTitleBar(Handle);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            WindowFx.PaintNow(this);
            arriving = WindowFx.Zoom(this, true, () =>
            {
                arriving = false;
                if (IsDisposed) return;
                WindowFx.EndFade(this);
                if (closing) Leave();
            });
            if (arriving) return;
            // Without the composer it only fades: a window that moves as well is moved by whole pixels, and that is seen.
            Anim.Run(this, 200, t => WindowFx.Fade(this, t), () => WindowFx.EndFade(this), Anim.SineInOut);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape) Finish(DialogResult.Cancel);
        }

        protected void Finish(DialogResult result)
        {
            if (closing) return;
            closing = true;
            pending = result;
            if (!arriving) Leave();
        }

        void Leave()
        {
            Action end = () =>
            {
                closingDone = true;
                DialogResult = pending;
            };
            float from = (float)Opacity;
            if (from >= 1 && WindowFx.Zoom(this, false, end)) return;
            Anim.Run(this, 160, t => WindowFx.Fade(this, from * (1 - t)), end, Anim.SineInOut);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // Windows restarting or shutting down: closed at once (held open, it blocked the restart).
            if (!closingDone && e.CloseReason != CloseReason.WindowsShutDown && e.CloseReason != CloseReason.TaskManagerClosing && e.CloseReason != CloseReason.ApplicationExitCall)
            {
                // Title-bar close or Alt+F4: fade out first, then close for real.
                e.Cancel = true;
                Finish(DialogResult.Cancel);
                return;
            }
            base.OnFormClosing(e);
        }
    }

    /// <summary>A window with content and a footer of buttons.</summary>
    class ThemedWindow : FadeForm
    {
        protected readonly Panel Footer = new BufferedPanel();
        protected readonly Panel Body = new BufferedPanel();
        readonly List<FlatButton> buttons = new List<FlatButton>();

        protected static int S(int v) { return Theme.S(v); }

        public ThemedWindow(string title, Size client) : base(title)
        {
            var p = Theme.Current;
            // Never larger than the screen it opens on (a small screen, a large scale).
            var room = Screen.FromPoint(Control.MousePosition).WorkingArea;
            ClientSize = new Size(Math.Min(client.Width, room.Width - S(40)), Math.Min(client.Height, room.Height - S(80)));
            MinimumSize = new Size(Math.Min(S(520), room.Width), Math.Min(S(360), room.Height));

            Footer.Dock = DockStyle.Bottom;
            Footer.Height = S(64);
            Footer.BackColor = p.Surface;
            Footer.Paint += (s, e) =>
            {
                using (var pen = new Pen(Theme.Current.Border)) e.Graphics.DrawLine(pen, 0, 0, Footer.Width, 0);
            };
            Footer.Resize += (s, e) => LayoutButtons();
            Body.Dock = DockStyle.Fill;
            Body.BackColor = p.Bg;
            Body.Padding = new Padding(S(16), S(16), S(16), S(16));
            Controls.Add(Body);
            Controls.Add(Footer);
        }

        protected FlatButton AddButton(string text, string glyph, ButtonKind kind, DialogResult result)
        {
            var b = new FlatButton(text, glyph, kind);
            b.Width = Math.Max(b.PreferredWidth, S(110));
            b.Click += (s, e) => Finish(result);
            b.TabIndex = buttons.Count;
            buttons.Add(b);
            Footer.Controls.Add(b);
            LayoutButtons();
            return b;
        }

        void LayoutButtons()
        {
            int x = Footer.Width - S(24);
            foreach (var b in buttons)
            {
                b.Location = new Point(x - b.Width, (Footer.Height - b.Height) / 2);
                x = b.Left - S(8);
            }
        }
    }

    /// <summary>Simple row for lists that only show text.</summary>
    class TextRow : IRowInfo
    {
        public RowKind Kind;
        public RowKind RowKind { get { return Kind; } }
        public string Sign { get { return ""; } }
        public int Dot { get { return 0; } }
    }
}
