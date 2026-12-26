using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Wisp
{
    /// <summary>
    /// A child window that Windows itself blends over what is under it (WS_EX_LAYERED, Windows 8 and later). It is painted
    /// once; changing its opacity then costs microseconds at any size and refresh rate, and what lies beneath goes on
    /// painting. (Moving one is not free, about half a frame: such windows fade, they do not travel.)
    /// </summary>
    static class Layer
    {
        static int style = -1;

        /// <summary>0 where Windows gives a control no transparency of its own (compatibility mode): there things change at once.</summary>
        public static int Style
        {
            get
            {
                if (style < 0) style = Probe() ? 0x00080000 : 0;
                return style;
            }
        }

        static bool Probe()
        {
            var host = new NativeWindow();
            var child = new NativeWindow();
            try
            {
                host.CreateHandle(new CreateParams { Caption = "" });
                child.CreateHandle(new CreateParams { Parent = host.Handle, Style = 0x40000000 /* WS_CHILD */, ExStyle = 0x00080000 });
                return true;
            }
            catch (System.ComponentModel.Win32Exception) { return false; }
            finally { child.DestroyHandle(); host.DestroyHandle(); }
        }

        [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);

        public static void Alpha(Control c, float a)
        {
            if (c.IsHandleCreated && !c.IsDisposed) SetLayeredWindowAttributes(c.Handle, 0, Byte(a), 2 /* LWA_ALPHA */);
        }

        public static byte Byte(float a) { return (byte)Math.Round(255 * Math.Max(0, Math.Min(1, a))); }
    }

    /// <summary>
    /// Content changes. A picture of what is there is laid over the place, the change happens and is painted underneath,
    /// then the new pushes the old out, from the side it lies on: tabs from the right and the left, lists from below and
    /// above. Nothing fades, darkens or shows through. The movement itself is Windows' work (Composer): it stays even at
    /// 60 Hz whatever the program is doing.
    /// </summary>
    static class Transition
    {
        /// <summary>How long the new content travels. The tab underline takes as long.</summary>
        public const int Travel = 320;
        /// <summary>Something small beside it (buttons, a line of text) changes where it stands.</summary>
        const int Swap = 110;
        /// <summary>The picture that has arrived gives way to the live page: what went on under it meanwhile (a pointer over a button, a chart) does not leap.</summary>
        public const int Land = 90;
        /// <summary>A chart or a row opens over the page, or goes back into its place.</summary>
        public const int Opening = 280;

        static readonly List<Overlay> active = new List<Overlay>();

        /// <summary>Ends every running transition at once (before a layout-wide change).</summary>
        public static void FinishAll()
        {
            foreach (var o in active.ToArray()) o.Finish();
        }

        public static void CrossFade(Control target, Action change, int ms = 180) { CrossFade(new[] { target }, change, ms); }

        /// <summary>The same place in another state (a filter, a colour): one dissolves into the other where it stands.</summary>
        public static void CrossFade(Control[] targets, Action change, int ms = 180)
        {
            Run(targets, change, made => { foreach (var o in made) o.Dissolve(ms); });
        }

        /// <summary>One content gives way to another. side: where the new one lies (1 to the right or below, -1 to the left or above).</summary>
        public static void Through(Control target, Action change, int side = 1, bool across = false) { Through(new[] { target }, change, side, across); }

        /// <summary>The first place is what moves; the others (buttons, a line of text) change with it where they stand.</summary>
        public static void Through(Control[] targets, Action change, int side = 1, bool across = false)
        {
            Run(targets, change, made => { foreach (var o in made) if (o.First) o.Push(side, across); else o.Dissolve(Swap); }, across);
        }

        /// <summary>Something in the page (a chart's tile, a row) opens over all of it. place: where it is, in the target's coordinates.</summary>
        public static void Open(Control target, Func<Rectangle> place, Action change) { Run(new[] { target }, change, made => { foreach (var o in made) o.Grow(place, true); }); }

        /// <summary>…and goes back into its place, asked for when the page is there again.</summary>
        public static void Shut(Control target, Func<Rectangle> place, Action change) { Run(new[] { target }, change, made => { foreach (var o in made) o.Grow(place, false); }); }

        /// <summary>Everything in the place gets another size (grew times the one it had): each thing grows and goes to where it stands then.</summary>
        /// <param name="drawn">What is drawn straight on the place and moves as well (the name of the program).</param>
        public static void Reflow(Control target, Action change, Func<float> grew, Func<Rectangle> drawn, int ms = 300)
        {
            var was = Spot.In(target, drawn());
            Run(new[] { target }, change, made => { foreach (var o in made) o.Reflow(was, Spot.In(target, drawn()), grew(), ms); });
        }

        /// <summary>A thing in a place, and where it is.</summary>
        internal class Spot
        {
            public Control Of;
            public Rectangle R;
            /// <summary>Only a surface: what lies on it goes its own way.</summary>
            public bool Ground;

            /// <summary>All that is seen of it, from the lowest up.</summary>
            public static List<Spot> In(Control target, Rectangle drawn)
            {
                var all = new List<Spot> { new Spot { R = drawn } };
                Take(target, Point.Empty, target.ClientRectangle, all);
                return all;
            }

            static void Take(Control c, Point at, Rectangle seen, List<Spot> all)
            {
                for (int i = c.Controls.Count - 1; i >= 0; i--)
                {
                    var k = c.Controls[i];
                    if (!k.Visible || k is Overlay) continue;
                    var p = new Point(at.X + k.Left, at.Y + k.Top);
                    var r = Rectangle.Intersect(new Rectangle(p, k.Size), seen);
                    if (r.Width < 2 || r.Height < 2) continue;
                    bool holds = !(k is IFloating) && k.Controls.Cast<Control>().Any(x => x.Visible && !(x is Overlay));
                    if (!holds || k is Card) all.Add(new Spot { Of = k, R = r, Ground = holds });
                    if (holds) Take(k, p, r, all);
                }
            }
        }

        /// <summary>A placeholder gives way to what was being read: that comes up a little as it appears.</summary>
        public static void Rise(Control target, Action change) { Run(new[] { target }, change, made => { foreach (var o in made) o.Rise(); }); }

        /// <param name="on">Content on its way in this place, moving across (or not), goes on meanwhile, and the new follows it.</param>
        static void Run(Control[] targets, Action change, Action<List<Overlay>> start, bool? on = null)
        {
            double t0 = Anim.Now;
            var made = Cover(targets, on);
            double t1 = Anim.Now;
            try { change(); }
            catch { foreach (var o in made) o.Finish(); throw; }
            double t2 = Anim.Now;
            // The new content is painted before it is let in: its first paint would hold up everything else that moves.
            foreach (var o in made) o.PaintBelow();
            start(made);
            if (Anim.FrameLog != null && targets.Length > 0)
                Anim.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "T\t{0:F1}\t{1}\tbefore {2:F1}\tchange {3:F1}\tafter {4:F1}",
                    t0, targets[0].GetType().Name + " " + targets[0].Width + "x" + targets[0].Height, t1 - t0, t2 - t1, Anim.Now - t2));
        }

        /// <summary>The old stays until what comes next is ready (it is still being read).</summary>
        public static Veil Begin(params Control[] targets)
        {
            double t0 = Anim.Now;
            var made = Cover(targets);
            var v = new Veil(made) { Laid = Anim.Now - t0 };
            // Whatever happens to the one who was to end it, the place does not stay covered.
            Anim.Delay(8000, () => v.End(null));
            return v;
        }

        public class Veil
        {
            readonly List<Overlay> covers;
            bool ended;
            /// <summary>How long the old took to be pictured (for the frame log).</summary>
            internal double Laid;

            internal Veil(List<Overlay> covers) { this.covers = covers; }

            public void End(Action change, int side = 1, bool across = false)
            {
                double t0 = Anim.Now;
                if (change != null) change();
                if (ended) return;
                ended = true;
                double t1 = Anim.Now;
                foreach (var o in covers) o.PaintBelow();
                double t2 = Anim.Now;
                foreach (var o in covers) if (o.First) o.Push(side, across); else o.Dissolve(Swap);
                if (Anim.FrameLog != null && covers.Count > 0)
                    Anim.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "T\t{0:F1}\tveil\tbefore {1:F1}\tchange {2:F1}\tpaint {3:F1}\tstart {4:F1}", t0, Laid, t1 - t0, t2 - t1, Anim.Now - t2));
            }
        }

        /// <summary>How long it takes to put a picture up (ms), as it was lately.</summary>
        static double laying = 12;

        /// <summary>Pictures of what is there over each place.</summary>
        static List<Overlay> Cover(Control[] targets, bool? on = null)
        {
            var made = new List<Overlay>();
            if (Layer.Style == 0) return made;
            var past = new List<Overlay>();
            double first = 0;
            Overlay last = null;
            foreach (var target in targets)
            {
                if (target == null || target.Parent == null || !target.IsHandleCreated || !target.Visible || target.Width < 2 || target.Height < 2) continue;
                // Drawn anew, never read back from the screen: a read waits for the graphics card, and one that had
                // dozed off held the whole window for a third of a second.
                // A card keeps its frame: only what is inside the rounded corners moves.
                var at = target.Bounds;
                if (target is Card) at.Inflate(-Theme.S(3), -Theme.S(3));
                if (at.Width < 2 || at.Height < 2) continue;
                var moving = on != null && made.Count == 0 ? active.FirstOrDefault(o => o.Parent == target.Parent && o.Bounds == at && o.Travels(on.Value)) : null;
                if (moving != null)
                {
                    // Nothing is stopped or laid anew: a picture of it would already be behind it when it is up.
                    foreach (var o in active.ToArray()) if (o != moving && (target.Contains(o) || (o.Parent == target.Parent && o.Bounds.IntersectsWith(at)))) o.Finish();
                    moving.First = true;
                    made.Add(moving);
                    continue;
                }
                double began = Anim.Now;
                var before = GdiBitmap.Create(at.Width, at.Height);
                if (before == null) continue;
                before.Put(target, target.Left - at.Left, target.Top - at.Top, false);
                var over = new List<Overlay>();
                foreach (var o in active.ToArray())
                {
                    // On its way already: what is on screen now is where this one starts.
                    if (o.Parent == target.Parent && o.Bounds.IntersectsWith(target.Bounds) && !made.Contains(o))
                    {
                        // (As it will be when this picture is up.)
                        o.DrawTo(before.Dc, o.Left - at.Left, o.Top - at.Top, laying);
                        over.Add(o);
                    }
                    else if (target.Contains(o)) over.Add(o);   // (it is in the picture)
                }
                var next = new Overlay(at, before) { First = made.Count == 0 };
                target.Parent.Controls.Add(next);
                next.BringToFront();
                // A tip or a menu on its way out stays above and ends its own fade.
                foreach (var card in target.Parent.Controls.OfType<IFloating>().Cast<Control>().ToList()) if (card.Visible) card.BringToFront();
                if (last == null) first = Anim.Now;
                bool shown = next.Lay();
                past.AddRange(over);
                if (!shown) { next.Finish(); continue; }
                active.Add(next);
                made.Add(next);
                last = next;
            }
            if (last != null)
            {
                // One wait for all of them: each one's own cost a frame of the screen before anything moved.
                last.Seen();
                laying += (Math.Min(40, Anim.Now - first) - laying) * 0.3;
            }
            // Only now, when the new pictures are over them.
            foreach (var o in past) o.Finish();
            return made;
        }

        internal class Overlay : Control
        {
            [DllImport("user32.dll")] static extern bool RedrawWindow(IntPtr h, ref RECT rect, IntPtr region, uint flags);
            [DllImport("gdi32.dll")] static extern int SaveDC(IntPtr dc);
            [DllImport("gdi32.dll")] static extern bool RestoreDC(IntPtr dc, int saved);
            [DllImport("gdi32.dll")] static extern int IntersectClipRect(IntPtr dc, int left, int top, int right, int bottom);
            [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }

            /// <summary>The place that moves (the others change where they stand).</summary>
            public bool First;

            /// <summary>A picture on its way: the same thing the composer shows, for drawing it into another picture.</summary>
            class Piece
            {
                public GdiBitmap Picture;
                public IntPtr Visual;
                public Composer.Path X, Y, Fade = new Composer.Path(1, 1, 1), Large = new Composer.Path(1, 1, 1);
                /// <summary>Seen only inside this frame (null: all over the place).</summary>
                public Frame In;
                /// <summary>One colour, as large as needed.</summary>
                public bool Plain;
            }

            /// <summary>A place with travelling edges: what lies in it is cut and faded with it.</summary>
            class Frame
            {
                public IntPtr Visual;
                public Composer.Path Left, Top, Right, Bottom, Fade = new Composer.Path(1, 1, 1);
            }

            /// <summary>From the lowest up; the first is the old state of the place.</summary>
            readonly List<Piece> pieces = new List<Piece>();
            GdiBitmap Old { get { return pieces[0].Picture; } }
            Composer.Scene scene;
            readonly List<Frame> frames = new List<Frame>();
            /// <summary>What has arrived in the end and gives way to the live page.</summary>
            IntPtr arrived;
            double began = Anim.Now;
            bool finished, landing, across;
            /// <summary>The page that travels to its place (null: this is another kind of change).</summary>
            Piece coming;

            /// <summary>Pages are moving here right now.</summary>
            public bool Travels(bool across) { return coming != null && this.across == across && !finished && !landing && Anim.Now - began < Travel - 20; }
            readonly object key = new object();
            /// <summary>What changed underneath meanwhile and waits to be seen.</summary>
            readonly List<Action> after = new List<Action>();

            public Overlay(Rectangle at, GdiBitmap old)
            {
                pieces.Add(new Piece { Picture = old });
                Bounds = at;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.Opaque, true);
                SetStyle(ControlStyles.Selectable, false);
            }

            protected override CreateParams CreateParams
            {
                // WS_EX_NOREDIRECTIONBITMAP: nothing of its own, only what the composer puts there. Layered: what is
                // underneath goes on painting.
                get { var p = base.CreateParams; p.ExStyle |= Layer.Style | 0x00200000; return p; }
            }

            protected override void OnHandleCreated(EventArgs e)
            {
                base.OnHandleCreated(e);
                Layer.Alpha(this, 1);
            }

            protected override void WndProc(ref Message m)
            {
                // The pointer is already with the new content underneath.
                if (m.Msg == 0x84 /* WM_NCHITTEST */) { m.Result = (IntPtr)(-1); return; }
                // Into another picture (a larger area changes at the same time): as it is on screen.
                if (m.Msg == 0x317 /* WM_PRINT */) { if (!Hidden) DrawTo(m.WParam, 0, 0); return; }
                base.WndProc(ref m);
            }

            /// <summary>Returns when what was handed over is on its way to the screen.</summary>
            public void Seen() { if (scene != null) scene.Show(true); }

            /// <summary>The old picture goes over the place (Seen: once it is there). False where Windows cannot do it.</summary>
            public bool Lay()
            {
                scene = Composer.Scene.On(Handle);
                if (scene == null) return false;
                return Show(pieces[0], null) && scene.Show(false);
            }

            /// <summary>What is on screen now, drawn into another picture.</summary>
            /// <param name="ahead">As it will be so many ms later.</param>
            public void DrawTo(IntPtr dc, int x, int y, double ahead = 0)
            {
                double now = Anim.Now - began + ahead;
                int saved = SaveDC(dc);
                IntersectClipRect(dc, x, y, x + Width, y + Height);
                foreach (var p in pieces)
                {
                    var f = p.In;
                    float fade = p.Fade.At(now) * (f != null ? f.Fade.At(now) : 1);
                    if (fade <= 0) continue;
                    int inner = SaveDC(dc);
                    if (f != null) IntersectClipRect(dc, x + (int)f.Left.At(now), y + (int)f.Top.At(now), x + (int)Math.Ceiling(f.Right.At(now)), y + (int)Math.Ceiling(f.Bottom.At(now)));
                    var size = p.Plain ? Size : p.Picture.Size;
                    float large = p.Large.At(now);
                    GdiBitmap.Blend(dc, x + (int)Math.Round(p.X.At(now)), y + (int)Math.Round(p.Y.At(now)), (int)Math.Round(size.Width * large), (int)Math.Round(size.Height * large), p.Picture, Layer.Byte(fade));
                    RestoreDC(dc, inner);
                }
                RestoreDC(dc, saved);
            }

            public void PaintBelow()
            {
                if (finished || Parent == null) return;
                var r = new RECT { Left = Left, Top = Top, Right = Right, Bottom = Bottom };
                // RDW_INVALIDATE | RDW_ALLCHILDREN | RDW_UPDATENOW
                RedrawWindow(Parent.Handle, ref r, IntPtr.Zero, 0x0001 | 0x0080 | 0x0100);
            }

            /// <summary>It lies over that one's place, higher up.</summary>
            bool Covers(Overlay o)
            {
                if (o == this || finished || landing || Parent == null || o.Parent == null || o.Parent == Parent || !Parent.Contains(o)) return false;
                return Bounds.IntersectsWith(Parent.RectangleToClient(o.Parent.RectangleToScreen(o.Bounds)));
            }

            /// <summary>
            /// False when it cannot start now. A list filled while its page is still travelling would change unseen and
            /// be there all at once at the end: it waits for the page, then gives way.
            /// </summary>
            bool Start(Action again)
            {
                if (finished || Parent == null) return false;
                var top = active.FirstOrDefault(o => o.Covers(this));
                if (top != null) { top.after.Add(again); return false; }
                // Covered itself: over before anyone sees it.
                foreach (var o in active.Where(Covers).ToList()) o.Finish();
                return true;
            }

            /// <summary>The old picture gives way to what is under it.</summary>
            public void Dissolve(int ms)
            {
                if (!Start(() => Dissolve(ms))) return;
                Fade(pieces[0], new Composer.Path(1, 0, ms));
                Go(ms, Finish);
            }

            /// <summary>What is now at this place comes in from the given side and moves the old out.</summary>
            public void Push(int side, bool across)
            {
                if (!Start(() => Push(side, across))) return;
                var fresh = Add(Below(), null);
                if (fresh == null) { Finish(); return; }
                arrived = fresh.Visual;
                double t = Anim.Now - began;
                scene.Begin = Stopwatch.GetTimestamp();
                began = Anim.Now;
                if (coming != null) Follow(fresh, side, t);
                else
                {
                    int dx = across ? side * Width : 0, dy = across ? 0 : side * Height;
                    Move(pieces[0], new Composer.Path(0, -dx, Travel), new Composer.Path(0, -dy, Travel));
                    Move(fresh, new Composer.Path(dx, 0, Travel), new Composer.Path(dy, 0, Travel));
                }
                coming = fresh;
                this.across = across;
                Go(Travel, Arrived);
            }

            /// <summary>
            /// One more page while others are still moving: it joins the strip next to the one that was coming, and the strip
            /// goes on at the speed it has. No stop, no step back.
            /// </summary>
            /// <param name="t">How long the strip has been on its way.</param>
            void Follow(Piece fresh, int side, double t)
            {
                float size = across ? Width : Height, pace = Way(coming).Pace(t), last = Way(coming).At(t), start = last + side * size, way = -start;
                // Back the other way: not so far on that the edge of the strip comes into sight.
                if (pace * way < 0) pace = Math.Sign(pace) * Math.Min(Math.Abs(pace), Math.Abs(last) / (0.15f * Travel));
                var still = new Composer.Path(0, 0, 1);
                foreach (var p in pieces)
                {
                    float at = p == fresh ? start : Way(p).At(t);
                    if (p != fresh && Math.Abs(at - start) < size - 1)
                    {
                        // Its place is taken: unseen so far, it goes; in sight, the new one comes up over it.
                        if (Math.Abs(at) >= size) { Fade(p, still); continue; }
                        Fade(fresh, new Composer.Path(0, 1, Swap));
                    }
                    var path = Composer.Path.On(at, at + way, Travel, pace);
                    Move(p, across ? path : still, across ? still : path);
                }
            }

            Composer.Path Way(Piece p) { return across ? p.X : p.Y; }

            public void Rise()
            {
                if (!Start(Rise)) return;
                var now = Below();
                if (now == null) { Finish(); return; }
                const int Long = 260;
                var ground = Plain(Parent.BackColor, null);
                if (ground != null) Fade(ground, new Composer.Path(0, 1, Long / 2));
                var fresh = Add(now, null);
                if (fresh == null) { Finish(); return; }
                Move(fresh, new Composer.Path(0, 0, 1), new Composer.Path(Theme.S(18), 0, Long));
                Fade(fresh, new Composer.Path(0, 1, Long * 2 / 3, Long / 5));
                arrived = fresh.Visual;
                Go(Long, Arrived);
            }

            /// <summary>
            /// Something small in the page (a chart's tile, a row) becomes all of it: one surface that grows from its place to
            /// the edges with a soft shadow round it. What it said grows with it and melts away while the whole comes up,
            /// growing too; the page behind sinks into its background. Not open: the same way back.
            /// </summary>
            public void Grow(Func<Rectangle> place, bool open)
            {
                if (!Start(() => Grow(place, open))) return;
                var small = Rectangle.Intersect(place(), ClientRectangle);
                // Out of sight: from the middle, and back there.
                bool seen = small.Width >= 8 && small.Height >= 8;
                if (!seen) { small = ClientRectangle; small.Inflate(-Width / 12, -Height / 12); }
                var now = Below();
                if (now == null) { Finish(); return; }
                var list = open ? Old : now;
                var tile = seen ? GdiBitmap.Create(small.Width, small.Height) : null;
                if (tile != null) GdiBitmap.BitBlt(tile.Dc, 0, 0, small.Width, small.Height, list.Dc, small.X, small.Y, GdiBitmap.SRCCOPY);
                Color surface = seen ? list.At(small.X + small.Width / 2, small.Y + Math.Min(Theme.S(3), small.Height / 2)) : Parent.BackColor;
                var page = open ? now : Old.Copy();

                // The page behind goes into its background and comes back out of it.
                var ground = Plain(Parent.BackColor, null);
                if (ground != null) Fade(ground, open ? new Composer.Path(0, 1, Opening / 2, Opening / 4) : new Composer.Path(1, 0, Opening / 2, Opening / 4));
                if (!open) Fade(pieces[0], new Composer.Path(0, 0, 1));   // (from here on it lies in the frame; the list itself is underneath)

                float round = Theme.S(10);
                // Three thin veils, each wider and fainter: a shadow with no edge of its own.
                for (int i = 3; i > 0; i--)
                {
                    int by = Theme.S(3) * i;
                    var shade = Cut(Way(small.Left - by, -by, open), Way(small.Top - by + Theme.S(2), -by, open), Way(small.Right + by, Width + by, open), Way(small.Bottom + by + Theme.S(2), Height + by, open), round + by);
                    Plain(Color.Black, shade);
                    float dark = Theme.Current.IsDark ? 0.07f : 0.035f;
                    Fade(shade, open ? new Composer.Path(0, dark, Opening / 3) : new Composer.Path(dark, 0, Opening / 2, Opening / 2));
                }
                var frame = Cut(Way(small.Left, 0, open), Way(small.Top, 0, open), Way(small.Right, Width, open), Way(small.Bottom, Height, open), round);
                Plain(surface, frame);
                // Both pictures are as wide as the frame at every moment, so nothing in it slides against its edges.
                float part = small.Width / (float)Width;
                var said = Add(tile, frame);
                if (said != null)
                {
                    Move(said, frame.Left, frame.Top);
                    Stretch(said, Way(1, 1 / part, open));
                    Fade(said, open ? new Composer.Path(1, 0, Opening * 4 / 10) : new Composer.Path(0, 1, Opening * 4 / 10, Opening * 6 / 10));
                }
                var whole = Add(page, frame);
                if (!open) now.Dispose();
                if (whole == null) { Finish(); return; }
                Move(whole, frame.Left, frame.Top);
                Stretch(whole, Way(part, 1, open));
                // (With no tile in sight the frame itself comes and goes, with all that is in it: never an empty page between.)
                if (seen) Fade(whole, open ? new Composer.Path(0, 1, Opening * 4 / 10, Opening / 20) : new Composer.Path(1, 0, Opening / 2, Opening * 3 / 10));
                arrived = frame.Visual;
                if (!seen) Fade(frame, open ? new Composer.Path(0, 1, Opening / 3) : new Composer.Path(1, 0, Opening / 2, Opening / 2));
                Go(Opening, Arrived);
            }

            /// <summary>
            /// Another size of everything: each thing goes to its new place and grows on the way there, what it says now coming
            /// up over what it said, both of the same size at every moment. (What draws straight on the page comes at the end.)
            /// </summary>
            public void Reflow(List<Spot> was, List<Spot> then, float grew, int ms)
            {
                if (!Start(() => Reflow(was, then, grew, ms))) return;
                var now = Below();
                if (now == null) { Finish(); return; }
                var ground = Plain(Parent.BackColor, null);
                if (ground != null) Fade(ground, new Composer.Path(0, 1, ms / 4));
                foreach (var s in was.Where(x => !then.Any(y => y.Of == x.Of)))
                {
                    var f = Cut(Still(s.R.Left), Still(s.R.Top), Still(s.R.Right), Still(s.R.Bottom), 0);
                    Put(Part(Old, s.R), f, s.R, s.R, 1, 1, ms);
                    Fade(f, new Composer.Path(1, 0, ms / 3));
                }
                foreach (var s in then)
                {
                    var b = was.FirstOrDefault(x => x.Of == s.Of);
                    Rectangle r = b == null ? s.R : b.R, to = s.R;
                    var f = Cut(new Composer.Path(r.Left, to.Left, ms), new Composer.Path(r.Top, to.Top, ms), new Composer.Path(r.Right, to.Right, ms), new Composer.Path(r.Bottom, to.Bottom, ms), s.Ground ? Theme.S(10) : 0);
                    if (b == null) Fade(f, new Composer.Path(0, 1, ms / 2, ms / 3));
                    if (s.Ground) { Plain(now.At(to.X + to.Width / 2, to.Y + Theme.S(5)), f); continue; }
                    if (b == null) { Put(Part(now, to), f, to, to, 1, 1, ms); continue; }
                    // (The old goes when the new covers it: a larger one leaves it standing at the right edge.)
                    var said = Put(Part(Old, r), f, r, to, 1, grew, ms);
                    if (said != null) Fade(said, new Composer.Path(1, 0, ms * 3 / 10, ms / 5));
                    var fresh = Put(Part(now, to), f, r, to, 1 / grew, 1, ms);
                    if (fresh != null) Fade(fresh, new Composer.Path(0, 1, ms * 4 / 10));
                }
                var whole = Add(now, null);
                if (whole == null) { Finish(); return; }
                Fade(whole, new Composer.Path(0, 1, ms / 3, ms * 2 / 3));
                Go(ms, Finish);
            }

            static Composer.Path Still(float v) { return new Composer.Path(v, v, 1); }

            /// <summary>A picture that keeps to the left edge of its frame: a long one from its top, a card or a button in the middle of the height.</summary>
            Piece Put(GdiBitmap picture, Frame f, Rectangle r, Rectangle then, float from, float to, int ms)
            {
                var p = Add(picture, f);
                if (p == null) return null;
                float y0 = r.Top, y1 = then.Top;
                if (Math.Max(r.Height, then.Height) < Theme.S(200)) { y0 += (r.Height - picture.Size.Height * from) / 2; y1 += (then.Height - picture.Size.Height * to) / 2; }
                Move(p, new Composer.Path(r.Left, then.Left, ms), new Composer.Path(y0, y1, ms));
                Stretch(p, new Composer.Path(from, to, ms));
                return p;
            }

            static GdiBitmap Part(GdiBitmap of, Rectangle r)
            {
                var b = GdiBitmap.Create(r.Width, r.Height);
                if (b != null) GdiBitmap.BitBlt(b.Dc, 0, 0, r.Width, r.Height, of.Dc, r.X, r.Y, GdiBitmap.SRCCOPY);
                return b;
            }

            static Composer.Path Way(float small, float whole, bool open) { return open ? new Composer.Path(small, whole, Opening) : new Composer.Path(whole, small, Opening); }

            static Composer.Path There(Composer.Path p) { return new Composer.Path(p.To, p.To, 1); }

            void Arrived()
            {
                landing = true;
                Composer.Path away = new Composer.Path(1, 0, Land), gone = new Composer.Path(0, 0, 1);
                bool empty = false;
                foreach (var f in frames)
                {
                    f.Left = There(f.Left); f.Top = There(f.Top); f.Right = There(f.Right); f.Bottom = There(f.Bottom);
                    if (f.Visual == arrived) { empty = f.Fade.To == 0; f.Fade = away; }
                    // The shadows go at once: left under what melts away, they darkened the whole page for a moment.
                    else Fade(f, gone);
                }
                foreach (var p in pieces)
                {
                    p.X = There(p.X);
                    p.Y = There(p.Y);
                    p.Large = There(p.Large);
                    if (p.Visual == arrived) p.Fade = away;
                    else if (p.In != null) p.Fade = There(p.Fade);
                    else Fade(p, gone);
                }
                if (empty) { Finish(); return; }
                scene.Fade(arrived, away);
                Go(Land, Finish);
                RunAfter();
            }

            // ---------- the pictures ----------

            bool Show(Piece p, Frame into)
            {
                p.In = into;
                p.Visual = scene.Add(p.Picture, into == null ? IntPtr.Zero : into.Visual);
                return p.Visual != IntPtr.Zero;
            }

            /// <summary>One more on top; null when there is no picture or no room for it.</summary>
            Piece Add(GdiBitmap picture, Frame into)
            {
                if (picture == null) return null;
                var p = new Piece { Picture = picture };
                pieces.Add(p);   // (from here on it is freed with the rest)
                return Show(p, into) ? p : null;
            }

            /// <summary>One colour over everything (in a frame: over all of it).</summary>
            Piece Plain(Color c, Frame into)
            {
                const int Side = 16;
                var b = GdiBitmap.Create(Side, Side);
                if (b == null) return null;
                using (var g = Graphics.FromHdc(b.Dc)) g.Clear(c);
                var p = Add(b, into);
                if (p == null) return null;
                p.Plain = true;
                float size = 2f * Math.Max(Width, Height) / Side;
                scene.Scale(p.Visual, new Composer.Path(size, size, 1), 0, 0);
                return p;
            }

            /// <summary>A new frame on top, with these edges.</summary>
            Frame Cut(Composer.Path left, Composer.Path top, Composer.Path right, Composer.Path bottom, float radius)
            {
                var f = new Frame { Visual = scene.Frame(), Left = left, Top = top, Right = right, Bottom = bottom };
                frames.Add(f);
                scene.Cut(f.Visual, left, top, right, bottom, radius);
                return f;
            }

            void Fade(Frame f, Composer.Path way) { f.Fade = way; scene.Fade(f.Visual, way); }

            void Move(Piece p, Composer.Path x, Composer.Path y) { p.X = x; p.Y = y; scene.Move(p.Visual, x, y); }
            void Stretch(Piece p, Composer.Path way) { p.Large = way; scene.Scale(p.Visual, way, 0, 0); }
            void Fade(Piece p, Composer.Path way) { p.Fade = way; scene.Fade(p.Visual, way); }

            void Go(int ms, Action then)
            {
                if (scene.Begin == 0) began = Anim.Now;
                scene.Begin = 0;
                if (!scene.Show(false)) { Finish(); return; }
                // Two refreshes more: Windows starts the movement with its own next frame.
                Anim.Run(key, ms + 40, t => { }, then, t => t);
            }

            void RunAfter()
            {
                var all = after.ToArray();
                after.Clear();
                foreach (var a in all) a();
            }

            /// <summary>A picture of what is at this place now: the change may have put another window there.</summary>
            GdiBitmap Below()
            {
                var b = GdiBitmap.Create(Width, Height);
                if (b == null) return null;
                using (var g = Graphics.FromHdc(b.Dc)) g.Clear(Parent.BackColor);
                // (the first in the list is the topmost)
                foreach (var c in Parent.Controls.Cast<Control>().Where(c => c.Visible && !(c is Overlay) && !(c is IFloating) && c.Bounds.IntersectsWith(Bounds)).Reverse())
                {
                    Settle(c);
                    b.Put(c, c.Left - Left, c.Top - Top, true);
                }
                return b;
            }

            static void Settle(Control c)
            {
                var s = c as ISettles;
                if (s != null) s.Settle();
                foreach (Control k in c.Controls) if (k.Visible) Settle(k);
            }

            public void Finish()
            {
                if (finished) return;
                finished = true;
                Anim.Cancel(key);
                active.Remove(this);
                if (Parent != null) Parent.Controls.Remove(this);
                Dispose();
                RunAfter();
            }

            /// <summary>Set while a picture of what lies underneath is taken.</summary>
            internal static bool Hidden;

            protected override void OnPaint(PaintEventArgs e) { }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    if (scene != null) scene.Dispose();
                    scene = null;
                    foreach (var p in pieces) p.Picture.Dispose();
                    pieces.Clear();
                }
                base.Dispose(disposing);
            }
        }
    }

    /// <summary>Lies over the rest of its window for a while (a tip, a menu) and fades by itself.</summary>
    interface IFloating { }

    /// <summary>
    /// Changes by degrees (a colour, a caption). In a picture that travels it is where it was going already: half-way,
    /// it would stay blurred the whole way and snap at the end.
    /// </summary>
    interface ISettles { void Settle(); }

    static class WindowFx
    {
        [DllImport("user32.dll")]
        static extern bool RedrawWindow(IntPtr hwnd, IntPtr rect, IntPtr region, uint flags);

        /// <summary>
        /// Paints the whole window now, while it is still transparent: the first paint (with code
        /// being compiled on first use) takes long enough to eat the start of a fade-in.
        /// </summary>
        public static void PaintNow(Form f)
        {
            // RDW_INVALIDATE | RDW_ERASE | RDW_ALLCHILDREN | RDW_UPDATENOW
            if (f.IsHandleCreated) RedrawWindow(f.Handle, IntPtr.Zero, IntPtr.Zero, 0x0001 | 0x0004 | 0x0080 | 0x0100);
        }

        /// <summary>
        /// A window's own way in and out: its picture comes nearer and appears (or draws back and goes), over the window
        /// itself, which is not seen meanwhile. False where it cannot be done.
        /// </summary>
        public static bool Zoom(Form f, bool open, Action done)
        {
            var g = new Ghost();
            double t0 = Anim.Now;
            if (!g.Take(f, open)) { g.Dispose(); return false; }
            if (Anim.FrameLog != null) Anim.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "Z\t{0:F1}\t{1} {2}\ttook {3:F1}", t0, f.GetType().Name, open ? "in" : "out", Anim.Now - t0));
            int ms = open ? 210 : 160;
            g.Go(open, ms);
            if (!open) Anim.Run(f, 70, t => Fade(f, 1 - t), null, t => t);
            Anim.Run(g, ms + 40, t => { }, () =>
            {
                if (!open || f.IsDisposed) { g.Dispose(); done(); return; }
                // The window with its shadow comes up under the picture, which then goes.
                Anim.Run(f, 90, t => { if (!f.IsDisposed) Fade(f, t); }, () => { done(); Anim.Delay(50, g.Dispose); }, t => t);
            }, t => t);
            return true;
        }

        /// <summary>The picture of a window, over it: clicks go through.</summary>
        sealed class Ghost : NativeWindow, IDisposable
        {
            [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int what, out RECT r, int size);
            [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
            [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int how);
            [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);
            [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }

            Composer.Scene scene;
            IntPtr frame;
            Size size;

            public bool Take(Form f, bool open)
            {
                RECT whole, seen;
                if (Layer.Style == 0 || !f.IsHandleCreated || !f.Visible) return false;
                if (!GetWindowRect(f.Handle, out whole) || DwmGetWindowAttribute(f.Handle, 9 /* what is seen of it, without the invisible border */, out seen, 16) != 0) return false;
                size = new Size(seen.Right - seen.Left, seen.Bottom - seen.Top);
                if (size.Width < 1 || size.Height < 1) return false;
                using (var picture = open ? GdiBitmap.Of(f.Handle, new Size(whole.Right - whole.Left, whole.Bottom - whole.Top), new Rectangle(seen.Left - whole.Left, seen.Top - whole.Top, size.Width, size.Height)) : AsSeen(f, new Point(seen.Left, seen.Top)))
                {
                    if (picture == null) return false;
                    try
                    {
                        CreateHandle(new CreateParams
                        {
                            Caption = "", Parent = f.Handle, X = seen.Left, Y = seen.Top, Width = size.Width, Height = size.Height,
                            Style = unchecked((int)0x80000000) /* WS_POPUP */,
                            // Layered | transparent (to clicks) | no activation | tool window | no surface of its own
                            ExStyle = 0x00080000 | 0x00000020 | 0x08000000 | 0x00000080 | 0x00200000 | (f.TopMost ? 0x00000008 : 0),
                        });
                    }
                    catch (System.ComponentModel.Win32Exception) { return false; }
                    SetLayeredWindowAttributes(Handle, 0, 255, 2);
                    scene = Composer.Scene.On(Handle);
                    if (scene == null) return false;
                    frame = scene.Frame();
                    if (scene.Add(picture, frame) == IntPtr.Zero) return false;
                    // Windows 11 rounds its windows; the picture has square corners.
                    if (OsInfo.Build >= 22000)
                        scene.Cut(frame, Still(0), Still(0), Still(size.Width), Still(size.Height), Theme.S(8));
                    if (open) scene.Fade(frame, Still(0));
                    if (!scene.Show(true)) return false;
                }
                ShowWindow(Handle, 4 /* SW_SHOWNOACTIVATE */);
                return true;
            }

            /// <summary>
            /// The title bar from the screen, the rest drawn anew. (Asked for the picture of a window that is seen, Windows
            /// makes it paint itself again, and its texts blink.)
            /// </summary>
            GdiBitmap AsSeen(Form f, Point corner)
            {
                var b = GdiBitmap.OfScreen(new Rectangle(corner, size));
                if (b == null) return null;
                var at = f.PointToScreen(Point.Empty);
                at.Offset(-corner.X, -corner.Y);
                using (var g = Graphics.FromHdc(b.Dc)) using (var brush = new SolidBrush(f.BackColor)) g.FillRectangle(brush, new Rectangle(at, f.ClientSize));
                foreach (var c in f.Controls.Cast<Control>().Where(c => c.Visible).Reverse()) b.Put(c, at.X + c.Left, at.Y + c.Top, false);
                return b;
            }

            static Composer.Path Still(float v) { return new Composer.Path(v, v, 1); }

            public void Go(bool open, int ms)
            {
                const float Far = 0.93f;
                scene.Scale(frame, open ? new Composer.Path(Far, 1, ms) : new Composer.Path(1, Far, ms), size.Width / 2f, size.Height / 2f);
                scene.Fade(frame, open ? new Composer.Path(0, 1, ms * 2 / 3) : new Composer.Path(1, 0, ms));
                scene.Show(false);
            }

            public void Dispose()
            {
                if (scene != null) scene.Dispose();
                scene = null;
                if (Handle != IntPtr.Zero) DestroyHandle();
            }
        }

        /// <summary>
        /// How much of the window shows. Windows refuses it where there is no screen (a disconnected session, a service):
        /// a fade is never a reason to fail, <see cref="EndFade"/> shows the window anyway.
        /// </summary>
        public static void Fade(Form f, double shown)
        {
            try { f.Opacity = shown; }
            catch (System.ComponentModel.Win32Exception) { }
        }

        /// <summary>
        /// The window is in: drops the layered style (layered windows repaint slower, which shows in
        /// every later animation) and redraws the window whole.
        /// </summary>
        public static void EndFade(Form f)
        {
            Fade(f, 1);
            f.AllowTransparency = false;
            // RDW_INVALIDATE | RDW_ERASE | RDW_FRAME | RDW_ALLCHILDREN
            if (f.IsHandleCreated) RedrawWindow(f.Handle, IntPtr.Zero, IntPtr.Zero, 0x0001 | 0x0004 | 0x0400 | 0x0080);
        }
    }

    /// <summary>A GDI bitmap selected into its own memory DC.</summary>
    sealed class GdiBitmap : IDisposable
    {
        public IntPtr Dc { get; private set; }
        public Size Size { get; private set; }
        /// <summary>The pixels, four bytes each, from the top row down.</summary>
        public IntPtr Bits { get; private set; }
        IntPtr bitmap, old;

        public const int SRCCOPY = 0x00CC0020;
        const int WM_PRINT = 0x0317;
        const int PRF_CHECKVISIBLE = 0x1, PRF_NONCLIENT = 0x2, PRF_CLIENT = 0x4, PRF_ERASEBKGND = 0x8, PRF_CHILDREN = 0x10;

        [StructLayout(LayoutKind.Sequential)]
        struct BLENDFUNCTION
        {
            public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat;
        }

        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr hdc, int[] info, uint usage, out IntPtr bits, IntPtr section, uint offset);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")] public static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int rop);
        [DllImport("msimg32.dll")] static extern bool AlphaBlend(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int sw, int sh, BLENDFUNCTION bf);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] static extern bool GetLayeredWindowAttributes(IntPtr hwnd, out uint key, out byte alpha, out uint flags);
        [DllImport("gdi32.dll")] static extern int SelectClipRgn(IntPtr hdc, IntPtr region);
        [DllImport("gdi32.dll")] static extern bool GdiFlush();
        [DllImport("gdi32.dll")] static extern int OffsetRgn(IntPtr region, int x, int y);

        GdiBitmap() { }

        public static GdiBitmap Create(int w, int h)
        {
            IntPtr screen = GetDC(IntPtr.Zero);
            try
            {
                var b = new GdiBitmap { Size = new Size(w, h) };
                b.Dc = CreateCompatibleDC(screen);
                IntPtr bits;
                b.bitmap = CreateDIBSection(screen, new[] { 40, w, -h, 1 | 32 << 16, 0, 0, 0, 0, 0, 0 }, 0, out bits, IntPtr.Zero, 0);
                b.Bits = bits;
                if (b.Dc == IntPtr.Zero || b.bitmap == IntPtr.Zero)
                {
                    b.Dispose();
                    return null;
                }
                b.old = SelectObject(b.Dc, b.bitmap);
                return b;
            }
            finally { ReleaseDC(IntPtr.Zero, screen); }
        }

        /// <summary>Renders a control and its visible children off-screen (WM_PRINT), without touching the screen.</summary>
        public static GdiBitmap Snap(Control c)
        {
            var b = Create(c.Width, c.Height);
            if (b != null) b.Put(c, 0, 0, false);
            return b;
        }

        /// <summary>A picture is being made (not the screen painted).</summary>
        internal static bool Printing { get; private set; }

        /// <summary>Draws a control into this picture at a place.</summary>
        /// <param name="bare">Without the pictures of transitions still running in it.</param>
        public void Put(Control c, int x, int y, bool bare)
        {
            if (x != 0 || y != 0)
            {
                // (each window draws from its own corner)
                using (var one = Create(c.Width, c.Height))
                {
                    if (one == null) return;
                    one.Put(c, 0, 0, bare);
                    BitBlt(Dc, x, y, c.Width, c.Height, one.Dc, 0, 0, SRCCOPY);
                }
                return;
            }
            bool outer = Printing;
            Transition.Overlay.Hidden = bare;
            Printing = true;
            try { SendMessage(c.Handle, WM_PRINT, Dc, (IntPtr)(PRF_CHECKVISIBLE | PRF_NONCLIENT | PRF_CLIENT | PRF_ERASEBKGND | PRF_CHILDREN)); }
            finally { Transition.Overlay.Hidden = false; Printing = outer; }
            Raise(c, 0, 0, bare);
        }

        /// <summary>
        /// Windows prints the children from the top one down, so of two that overlap the lower one ends up on top. Those
        /// that lie over another are drawn once more, in their order.
        /// </summary>
        void Raise(Control c, int x, int y, bool bare)
        {
            // (the first in the list is the topmost)
            var all = c.Controls.Cast<Control>().Where(k => k.Visible && k.IsHandleCreated && k.Width > 0 && k.Height > 0).ToList();
            for (int i = all.Count - 1; i >= 0; i--)
            {
                var k = all[i];
                bool over = false;
                for (int j = i + 1; j < all.Count && !over; j++) over = all[j].Bounds.IntersectsWith(k.Bounds);
                if (over) Over(k, x + k.Left, y + k.Top, bare);
                else if (k.Controls.Count > 0) Raise(k, x + k.Left, y + k.Top, bare);
            }
        }

        /// <summary>A control over what is already in this picture: in its own shape and as see-through as it is now.</summary>
        void Over(Control c, int x, int y, bool bare)
        {
            using (var one = Create(c.Width, c.Height))
            {
                if (one == null) return;
                // One that leaves itself out of pictures (a menu on its way out) shows what is under it.
                BitBlt(one.Dc, 0, 0, c.Width, c.Height, Dc, x, y, SRCCOPY);
                one.Put(c, 0, 0, bare);
                uint key, flags;
                byte alpha;
                if (!GetLayeredWindowAttributes(c.Handle, out key, out alpha, out flags) || (flags & 2 /* LWA_ALPHA */) == 0) alpha = 255;
                var shape = c.Region;
                IntPtr clip = IntPtr.Zero;
                if (shape != null) using (var g = Graphics.FromHwnd(c.Handle)) clip = shape.GetHrgn(g);
                if (clip != IntPtr.Zero) { OffsetRgn(clip, x, y); SelectClipRgn(Dc, clip); }
                Blend(Dc, x, y, c.Width, c.Height, one, alpha);
                if (clip != IntPtr.Zero) { SelectClipRgn(Dc, IntPtr.Zero); shape.ReleaseHrgn(clip); }
            }
        }

        public static void Blend(IntPtr dst, int x, int y, int w, int h, GdiBitmap src, byte alpha)
        {
            var bf = new BLENDFUNCTION { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = alpha, AlphaFormat = 0 };
            AlphaBlend(dst, x, y, w, h, src.Dc, 0, 0, src.Size.Width, src.Size.Height, bf);
        }

        /// <summary>The colour at a point.</summary>
        public Color At(int x, int y)
        {
            GdiFlush();
            return Color.FromArgb(255, Color.FromArgb(Marshal.ReadInt32(Bits, (y * Size.Width + x) * 4)));
        }

        [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);

        /// <summary>A part of a window as it is on the screen, its title bar with it. place: relative to the window's corner.</summary>
        public static GdiBitmap Of(IntPtr window, Size whole, Rectangle place)
        {
            using (var all = Create(whole.Width, whole.Height))
            {
                if (all == null || !PrintWindow(window, all.Dc, 2 /* PW_RENDERFULLCONTENT */)) return null;
                var b = Create(place.Width, place.Height);
                if (b != null) BitBlt(b.Dc, 0, 0, place.Width, place.Height, all.Dc, place.X, place.Y, SRCCOPY);
                return b;
            }
        }

        public static GdiBitmap OfScreen(Rectangle r)
        {
            var b = Create(r.Width, r.Height);
            if (b == null) return null;
            var screen = GetDC(IntPtr.Zero);
            BitBlt(b.Dc, 0, 0, r.Width, r.Height, screen, r.X, r.Y, SRCCOPY);
            ReleaseDC(IntPtr.Zero, screen);
            return b;
        }

        public GdiBitmap Copy()
        {
            var b = Create(Size.Width, Size.Height);
            if (b != null) BitBlt(b.Dc, 0, 0, Size.Width, Size.Height, Dc, 0, 0, SRCCOPY);
            return b;
        }

        public void Dispose()
        {
            if (Dc != IntPtr.Zero)
            {
                if (old != IntPtr.Zero) SelectObject(Dc, old);
                DeleteDC(Dc);
                Dc = IntPtr.Zero;
            }
            if (bitmap != IntPtr.Zero)
            {
                DeleteObject(bitmap);
                bitmap = IntPtr.Zero;
            }
        }
    }
}
