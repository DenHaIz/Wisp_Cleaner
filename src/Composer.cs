using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;

namespace Wisp
{
    /// <summary>
    /// Pictures that Windows itself moves and blends on the graphics card (DirectComposition, Windows 8 and later). The
    /// whole movement is handed over at once and runs in the desktop's own process: however busy the program is meanwhile,
    /// no frame is late. A change shows complete or not at all, so nothing half-made is ever seen.
    /// </summary>
    static unsafe class Composer
    {
        [DllImport("d3d11.dll")]
        static extern int D3D11CreateDevice(IntPtr adapter, int type, IntPtr software, uint flags, int[] levels, int count, int sdk, out IntPtr device, out int level, out IntPtr context);
        [DllImport("dcomp.dll")] static extern int DCompositionCreateDevice(IntPtr dxgi, ref Guid iid, out IntPtr device);
        [DllImport("gdi32.dll")] static extern bool GdiFlush();

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int PlainF(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateF(IntPtr self, out IntPtr made);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int TargetF(IntPtr self, IntPtr window, int topmost, out IntPtr target);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int SurfaceF(IntPtr self, uint w, uint h, int format, int alpha, out IntPtr surface);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int StateF(IntPtr self, out int valid);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int PointerF(IntPtr self, IntPtr value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FloatF(IntPtr self, float value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int IntF(IntPtr self, int value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int AddF(IntPtr self, IntPtr visual, int above, IntPtr reference);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CubicF(IntPtr self, double begin, float c0, float c1, float c2, float c3);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int BeginF(IntPtr self, long at);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int EndF(IntPtr self, double at, float value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int DrawF(IntPtr self, IntPtr rect, ref Guid iid, out IntPtr texture, out Point offset);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void UpdateF(IntPtr self, IntPtr resource, uint sub, uint* box, IntPtr data, uint row, uint depth);

        static readonly object gate = new object();
        static IntPtr d3d, context, device;
        static bool broken;
        static double retryAt;

        /// <summary>Loads the graphics part ahead (its first use takes a tenth of a second). Any thread.</summary>
        public static void Warm() { Ready(); }

        /// <summary>False where Windows cannot do it: there things change at once, without movement.</summary>
        static bool Ready()
        {
            lock (gate)
            {
                if (device != IntPtr.Zero)
                {
                    // The graphics driver was replaced or restarted: everything of the old one is dead.
                    int valid;
                    if (Dxgi.Method<StateF>(device, 26)(device, out valid) == 0 && valid != 0) return true;
                    Close();
                }
                if (broken && Anim.Now < retryAt) return false;
                try { if (Open()) { broken = false; return true; } }
                catch (DllNotFoundException) { }
                catch (EntryPointNotFoundException) { }
                Close();
                broken = true;
                retryAt = Anim.Now + 10000;
                return false;
            }
        }

        static bool Open()
        {
            int level;
            // The card the desktop is on; without one, Windows' own renderer.
            if (D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, 0x20 /* BGRA */, null, 0, 7, out d3d, out level, out context) != 0
                && D3D11CreateDevice(IntPtr.Zero, 5, IntPtr.Zero, 0x20, null, 0, 7, out d3d, out level, out context) != 0) return false;
            IntPtr dxgi;
            var iid = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
            if (Marshal.QueryInterface(d3d, ref iid, out dxgi) != 0) return false;
            var want = new Guid("C37EA93A-E7AA-450D-B16F-9746CB0407F3");
            int r = DCompositionCreateDevice(dxgi, ref want, out device);
            Marshal.Release(dxgi);
            return r == 0 && device != IntPtr.Zero;
        }

        static void Close()
        {
            Free(ref device);
            Free(ref context);
            Free(ref d3d);
        }

        static void Free(ref IntPtr p)
        {
            if (p != IntPtr.Zero) Marshal.Release(p);
            p = IntPtr.Zero;
        }

        /// <summary>A value over time: a short start, a longer soft landing, at most twice the average speed.</summary>
        public struct Path
        {
            const float Turn = 0.35f;
            public readonly float From, To;
            public readonly int Ms, Wait;
            /// <summary>Taken over in the middle of another movement: the speed it had (a millisecond's way).</summary>
            readonly float pace;
            readonly bool going;

            /// <param name="wait">It stands this long before it goes.</param>
            public Path(float from, float to, int ms, int wait = 0) { From = from; To = to; Ms = ms; Wait = wait; pace = 0; going = false; }

            Path(float from, float to, int ms, float pace) { From = from; To = to; Ms = ms; Wait = 0; this.pace = pace; going = true; }

            /// <summary>Goes on from here at the speed it has, and comes to rest at another place.</summary>
            public static Path On(float from, float to, int ms, float pace) { return new Path(from, to, ms, pace); }

            /// <summary>The speed at a moment, a millisecond's way.</summary>
            public float Pace(double ms) { return At(ms + 0.5) - At(ms - 0.5); }

            public float At(double ms)
            {
                if (Ms == 0) return To;
                if (going)
                {
                    if (ms >= Ms) return To;
                    float x = (float)Math.Max(0, Math.Min(1, ms / Ms)), v = pace * Ms, way = To - From;
                    return From + x * (v + x * (3 * way - 2 * v + x * (v - 2 * way)));
                }
                return From + (To - From) * Ease((float)Math.Max(0, Math.Min(1, (ms - Wait) / Ms)));
            }

            public static float Ease(float t) { return t < Turn ? t * t / Turn : 1 - (1 - t) * (1 - t) / (1 - Turn); }

            /// <summary>The same as two polynomials, the way Windows takes them: from the start and from the turn on.</summary>
            internal void Give(Action<double, float, float, float, float> part)
            {
                float d = To - From, t = Ms / 1000f, w = Wait / 1000f;
                if (going) { float v = pace * 1000; part(0, From, v, (3 * d / t - 2 * v) / t, (v - 2 * d / t) / (t * t)); return; }
                if (Wait > 0) part(0, From, 0, 0, 0);
                part(w, From, 0, d / (Turn * t * t), 0);
                part(w + Turn * t, From + d * Turn, 2 * d / t, -d / ((1 - Turn) * t * t), 0);
            }
        }

        /// <summary>The pictures over one window, the later the higher. All calls on the interface thread.</summary>
        public sealed class Scene : IDisposable
        {
            IntPtr target, root;
            /// <summary>The topmost picture in each frame.</summary>
            readonly Dictionary<IntPtr, IntPtr> last = new Dictionary<IntPtr, IntPtr>();
            readonly List<IntPtr> owned = new List<IntPtr>();

            /// <summary>
            /// The moment what is animated from now on begins (a Stopwatch time; 0: with the next frame). A movement that is taken
            /// over needs it: only a known beginning tells exactly where things stand.
            /// </summary>
            public long Begin;

            Scene() { }

            /// <summary>Null where it cannot be done.</summary>
            public static Scene On(IntPtr window)
            {
                if (!Ready()) return null;
                var s = new Scene();
                if (Dxgi.Method<TargetF>(device, 6)(device, window, 1, out s.target) == 0
                    && Dxgi.Method<CreateF>(device, 7)(device, out s.root) == 0
                    && Dxgi.Method<PointerF>(s.target, 3)(s.target, s.root) == 0) return s;
                s.Dispose();
                return null;
            }

            /// <summary>An empty place on top of the others: what is put into it is cut, moved and faded with it.</summary>
            public IntPtr Frame()
            {
                IntPtr visual;
                if (Dxgi.Method<CreateF>(device, 7)(device, out visual) != 0) return IntPtr.Zero;
                owned.Add(visual);
                Dxgi.Method<IntF>(visual, 12)(visual, 0 /* smooth edges */);
                Put(visual, root);
                return visual;
            }

            void Put(IntPtr visual, IntPtr into)
            {
                IntPtr under;
                last.TryGetValue(into, out under);
                Dxgi.Method<AddF>(into, 16)(into, visual, 1, under);
                last[into] = visual;
            }

            /// <summary>Only what lies inside these edges is seen; the edges travel.</summary>
            public void Cut(IntPtr visual, Path left, Path top, Path right, Path bottom, float radius)
            {
                IntPtr clip;
                if (Dxgi.Method<CreateF>(device, 24)(device, out clip) != 0) return;
                owned.Add(clip);
                Animate(left, a => Dxgi.Method<PointerF>(clip, 3)(clip, a));
                Animate(top, a => Dxgi.Method<PointerF>(clip, 5)(clip, a));
                Animate(right, a => Dxgi.Method<PointerF>(clip, 7)(clip, a));
                Animate(bottom, a => Dxgi.Method<PointerF>(clip, 9)(clip, a));
                for (int i = 12; i <= 26; i += 2) Dxgi.Method<FloatF>(clip, i)(clip, radius);
                Dxgi.Method<PointerF>(visual, 13)(visual, clip);
            }

            /// <summary>Larger or smaller about a point.</summary>
            public void Scale(IntPtr visual, Path size, float x, float y)
            {
                IntPtr t;
                if (Dxgi.Method<CreateF>(device, 13)(device, out t) != 0) return;
                owned.Add(t);
                Animate(size, a => Dxgi.Method<PointerF>(t, 3)(t, a));
                Animate(size, a => Dxgi.Method<PointerF>(t, 5)(t, a));
                Dxgi.Method<FloatF>(t, 8)(t, x);
                Dxgi.Method<FloatF>(t, 10)(t, y);
                Dxgi.Method<IntF>(visual, 11)(visual, 1 /* smooth */);
                Dxgi.Method<PointerF>(visual, 7)(visual, t);
            }

            /// <summary>Adds a picture on top (into: of a frame's others); 0 when it failed.</summary>
            public IntPtr Add(GdiBitmap b, IntPtr into = default(IntPtr))
            {
                IntPtr surface, visual, texture;
                Point at;
                int w = b.Size.Width, h = b.Size.Height;
                if (Dxgi.Method<SurfaceF>(device, 8)(device, (uint)w, (uint)h, 87 /* B8G8R8A8 */, 3 /* opaque */, out surface) != 0) return IntPtr.Zero;
                owned.Add(surface);
                var iid = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
                if (Dxgi.Method<DrawF>(surface, 3)(surface, IntPtr.Zero, ref iid, out texture, out at) != 0) return IntPtr.Zero;
                GdiFlush();
                uint* box = stackalloc uint[6];
                box[0] = (uint)at.X; box[1] = (uint)at.Y; box[2] = 0; box[3] = (uint)(at.X + w); box[4] = (uint)(at.Y + h); box[5] = 1;
                Dxgi.Method<UpdateF>(context, 48)(context, texture, 0, box, b.Bits, (uint)w * 4, 0);
                Marshal.Release(texture);
                if (Dxgi.Method<PlainF>(surface, 4)(surface) != 0) return IntPtr.Zero;
                if (Dxgi.Method<CreateF>(device, 7)(device, out visual) != 0) return IntPtr.Zero;
                owned.Add(visual);
                Dxgi.Method<PointerF>(visual, 15)(visual, surface);
                Put(visual, into == IntPtr.Zero ? root : into);
                return visual;
            }

            public void Move(IntPtr visual, Path x, Path y)
            {
                // (A place that stays is told too: a picture begins in the corner.)
                if (x.From != x.To || x.To != 0) Animate(x, a => Dxgi.Method<PointerF>(visual, 3)(visual, a));
                if (y.From != y.To || y.To != 0) Animate(y, a => Dxgi.Method<PointerF>(visual, 5)(visual, a));
            }

            public void Fade(IntPtr visual, Path p)
            {
                IntPtr effect;
                if (Dxgi.Method<CreateF>(device, 23)(device, out effect) != 0) return;
                owned.Add(effect);
                Animate(p, a => Dxgi.Method<PointerF>(effect, 3)(effect, a));
                Dxgi.Method<PointerF>(visual, 10)(visual, effect);
            }

            void Animate(Path p, Func<IntPtr, int> set)
            {
                IntPtr a;
                if (Dxgi.Method<CreateF>(device, 25)(device, out a) != 0) return;
                owned.Add(a);
                if (Begin != 0) Dxgi.Method<BeginF>(a, 4)(a, Begin);
                var cubic = Dxgi.Method<CubicF>(a, 5);
                p.Give((at, c0, c1, c2, c3) => cubic(a, at, c0, c1, c2, c3));
                Dxgi.Method<EndF>(a, 8)(a, (p.Wait + p.Ms) / 1000.0, p.To);
                set(a);
            }

            /// <summary>Hands everything over, at once. wait: returns when it is on its way to the screen.</summary>
            public bool Show(bool wait)
            {
                if (device == IntPtr.Zero || Dxgi.Method<PlainF>(device, 3)(device) != 0) return false;
                if (wait) Dxgi.Method<PlainF>(device, 4)(device);
                return true;
            }

            public void Dispose()
            {
                if (target != IntPtr.Zero) Dxgi.Method<PointerF>(target, 3)(target, IntPtr.Zero);
                foreach (var p in owned) Marshal.Release(p);
                owned.Clear();
                Free(ref root);
                Free(ref target);
                if (device != IntPtr.Zero) Dxgi.Method<PlainF>(device, 3)(device);
            }
        }
    }
}
