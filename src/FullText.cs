using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Wisp
{
    /// <summary>
    /// A text that did not fit its place is shown whole when the pointer rests on it, anywhere in the program.
    /// Nothing is measured while painting: only when the pointer has come to rest is the control under it asked to draw
    /// itself once more into nothing, and the text at that point is looked at (<see cref="TextDraw.Looking"/>).
    /// </summary>
    sealed class FullText : IMessageFilter
    {
        /// <summary>A little after the control's own card: the text goes into that one when there is one.</summary>
        const int Wait = SoftTip.Wait + 80;

        static FullText only;
        readonly Timer timer = new Timer();
        double moved;
        Point last = new Point(int.MinValue, 0);
        bool waiting;
        /// <summary>The card is up for a text here (screen coordinates).</summary>
        Rectangle place;

        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);

        FullText() { timer.Tick += (s, e) => Tick(); }

        /// <summary>From here on, for every window of this thread.</summary>
        public static void Start()
        {
            if (only != null) return;
            Application.AddMessageFilter(only = new FullText());
        }

        public bool PreFilterMessage(ref Message m)
        {
            switch (m.Msg)
            {
                case 0x200: Moved(); break;                                   // WM_MOUSEMOVE
                case 0x20A: Away(); Rest(); break;                            // the wheel: something else is under the pointer now
                case 0x2A3:                                                   // WM_MOUSELEAVE
                    // (It comes too when a card goes out over the control: the pointer has not moved then, and the wait goes on.)
                    if (!place.Contains(Cursor.Position)) Away();
                    break;
                case 0x201: case 0x204: case 0x207: case 0x100: case 0x104:   // a button or a key
                    Away();
                    waiting = false;
                    break;
            }
            return false;
        }

        void Moved()
        {
            // (Windows repeats the message without a move whenever windows change.)
            var at = Cursor.Position;
            if (at == last) return;
            last = at;
            if (!place.IsEmpty && !place.Contains(at)) Away();
            if (place.IsEmpty) Rest();
        }

        void Rest()
        {
            moved = Anim.Now;
            waiting = true;
            if (timer.Enabled) return;
            timer.Interval = Wait;
            timer.Start();
        }

        void Tick()
        {
            timer.Stop();
            if (!waiting) return;
            double left = moved + Wait - Anim.Now;
            if (left > 10) { timer.Interval = (int)left; timer.Start(); return; }
            waiting = false;
            var form = Form.ActiveForm;
            if (form == null || !form.Enabled || Control.MouseButtons != MouseButtons.None) return;
            // Another program's window may lie over this one.
            var seen = Control.FromChildHandle(WindowFromPoint(Cursor.Position));
            if (seen == null || seen.FindForm() != form) return;
            Rectangle r;
            string text = Under(form, out r);
            if (text == null) return;
            var card = HoverCard.Now;
            if (card != null && card.FindForm() == form) { card.Add(text); return; }
            SoftTip.ShowText(form, text, form.RectangleToClient(r));
            place = r;
        }

        void Away()
        {
            if (place.IsEmpty) return;
            place = Rectangle.Empty;
            SoftTip.HideText();
        }

        /// <summary>The whole of the text under the pointer when it is drawn cut there, with its place on the screen; null when it fits.</summary>
        public static string Under(Form form, out Rectangle place)
        {
            return At(form, Cursor.Position, out place);
        }

        internal static string At(Form form, Point screen, out Rectangle place)
        {
            place = Rectangle.Empty;
            if (form == null || !form.RectangleToScreen(form.ClientRectangle).Contains(screen)) return null;
            var c = Deepest(form, screen);
            var look = new TextLook { At = c.PointToClient(screen) };
            var before = TextDraw.Looking;
            TextDraw.Looking = look;
            try
            {
                var list = c as ThemedListView;
                if (list != null) list.Look(look.At);
                else Painter.Paint(c, look.At);
            }
            catch (Exception ex) { if (ex is OutOfMemoryException) throw; return null; }
            finally { TextDraw.Looking = before; }
            if (look.Text == null) return null;
            place = c.RectangleToScreen(Rectangle.Intersect(look.Place, c.ClientRectangle));
            return look.Text;
        }

        /// <summary>What is seen at that point: disabled controls too, which get no mouse messages.</summary>
        static Control Deepest(Control c, Point screen)
        {
            foreach (Control child in c.Controls)
            {
                if (!child.Visible || child is HoverCard || !child.IsHandleCreated) continue;
                if (child.RectangleToScreen(child.ClientRectangle).Contains(screen)) return Deepest(child, screen);
            }
            return c;
        }

        /// <summary>Has a control painted into nothing.</summary>
        sealed class Painter : Control
        {
            static readonly Painter it = new Painter();

            public static void Paint(Control c, Point at)
            {
                using (var b = new Bitmap(1, 1))
                using (var g = Graphics.FromImage(b))
                using (var e = new PaintEventArgs(g, new Rectangle(at, new Size(1, 1))))
                    it.InvokePaint(c, e);
            }
        }
    }

    /// <summary>Asked of the drawing: which text lies at a point, and was it cut?</summary>
    sealed class TextLook
    {
        public Point At;
        public string Text;
        public Rectangle Place;

        public void See(string text, Font font, Rectangle r, TextFormatFlags f)
        {
            if (!r.Contains(At)) return;
            // (The last one drawn at the point is the one that is seen.)
            bool cut = TextDraw.IsCut(text, font, r, f);
            Text = cut ? text : null;
            Place = r;
        }
    }
}
