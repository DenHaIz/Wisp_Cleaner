using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.CompilerServices;
using System.Windows.Forms;

namespace Wisp
{
    /// <summary>
    /// Tips in the app's own style: a small card that rises beside the control. Used like
    /// System.Windows.Forms.ToolTip (SetToolTip), so every control's note looks and moves alike.
    /// </summary>
    class SoftTip : IDisposable
    {
        class Entry { public string Text, Title; public Func<Rectangle> Where; }

        readonly Dictionary<Control, Entry> entries = new Dictionary<Control, Entry>();

        /// <summary>One card per window, on top of everything in it.</summary>
        static readonly ConditionalWeakTable<Form, HoverCard> cards = new ConditionalWeakTable<Form, HoverCard>();
        /// <summary>How long the pointer rests on something before its note comes up (ms).</summary>
        public const int Wait = 700;
        static readonly object waitKey = new object();
        static Control over;
        static HoverCard open;
        static double closedAt = -1e9;

        /// <summary>
        /// title: the first line (null: the control's own caption); where: the part of the control the tip is about
        /// (null: all of it). An empty text takes the tip away. A new text shows at once when the pointer is on the control.
        /// </summary>
        public void SetToolTip(Control c, string text, string title = null, Func<Rectangle> where = null)
        {
            Entry e;
            bool known = entries.TryGetValue(c, out e);
            if (!known)
            {
                if (string.IsNullOrEmpty(text)) return;
                entries[c] = e = new Entry();
                c.MouseEnter += (s, a) => Enter(c);
                c.MouseLeave += (s, a) => Leave(c);
                c.MouseDown += (s, a) => Leave(c, true);
                c.VisibleChanged += (s, a) => { if (!c.Visible) Leave(c); };
                c.Disposed += (s, a) => { Leave(c); entries.Remove(c); };
            }
            if (e.Text == text && e.Title == title) return;
            e.Text = text;
            e.Title = title;
            e.Where = where;
            // (The first tip of a control the pointer has entered already counts as entering it.)
            if (over == c || (!known && Under(c)))
                if (string.IsNullOrEmpty(text)) Close();
                else Enter(c);
        }

        static bool Under(Control c)
        {
            return c.IsHandleCreated && c.Visible && c.ClientRectangle.Contains(c.PointToClient(Cursor.Position));
        }

        /// <summary>The note at once, without the wait: the control was pressed.</summary>
        public void ShowNow(Control c)
        {
            Entry e;
            if (!entries.TryGetValue(c, out e)) return;
            over = c;
            Anim.Cancel(waitKey);
            Show(c, e);
        }

        /// <summary>Takes the note of a control away (the keyboard went on).</summary>
        public void HideNow(Control c) { Leave(c); }

        void Enter(Control c)
        {
            Entry e;
            if (!entries.TryGetValue(c, out e)) return;
            over = c;
            if (string.IsNullOrEmpty(e.Text)) return;
            Action show = () => { if (over == c) Show(c, e); };
            // Going from one button to the next, the card follows; the first one waits a moment.
            if (open != null || Anim.Now - closedAt < 250) Anim.Run(waitKey, 60, t => { }, show, t => t);
            else Anim.Run(waitKey, Wait, t => { }, show, t => t);
        }

        static void Leave(Control c, bool pressed = false)
        {
            if (over != c && !pressed) return;
            over = null;
            Anim.Cancel(waitKey);
            Close();
        }

        static void Close()
        {
            if (open == null) return;
            open.Close();
            open = null;
            closedAt = Anim.Now;
        }

        static HoverCard CardOf(Form form)
        {
            HoverCard card;
            if (cards.TryGetValue(form, out card)) return card;
            card = new HoverCard { Inset = 0 };
            cards.Add(form, card);
            form.Controls.Add(card);
            return card;
        }

        /// <summary>The whole of a text that is cut where it stands (<see cref="FullText"/>), in the same card.</summary>
        internal static void ShowText(Form form, string text, Rectangle at)
        {
            open = CardOf(form);
            open.Open("", new[] { Tuple.Create(text, Theme.Current.Text, Theme.UiFont) }, "", Theme.Current.Accent, at, form.ClientRectangle);
        }

        internal static void HideText() { Close(); }

        static void Show(Control c, Entry e)
        {
            var form = c.FindForm();
            if (form == null || string.IsNullOrEmpty(e.Text) || !c.Visible || c.IsDisposed || !form.Enabled || Form.ActiveForm != form) return;
            var card = CardOf(form);
            var part = e.Where != null ? e.Where() : c.ClientRectangle;
            var at = form.RectangleToClient(c.RectangleToScreen(part));
            string title = e.Title ?? (c is FlatButton || c is ToggleSwitch ? c.Text : "");
            var lines = new List<Tuple<string, Color, Font>>();
            // Without a caption of its own the note itself is the text.
            if (e.Text != title) lines.Add(Tuple.Create(e.Text, title.Length > 0 ? Theme.Current.TextDim : Theme.Current.Text, Theme.UiFont));
            card.Open(title, lines, "", Theme.Current.Accent, at, form.ClientRectangle);
            open = card;
        }

        public void Dispose()
        {
            if (over != null && entries.ContainsKey(over)) Leave(over);
            entries.Clear();
        }
    }
}
