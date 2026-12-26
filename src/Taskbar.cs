using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Wisp
{
    /// <summary>
    /// The running job on the program's taskbar button (green fill, red when it failed) and a flash when a long job
    /// ends while the window is in the background. UI thread; any failure is ignored (an old shell, no taskbar).
    /// </summary>
    static class Taskbar
    {
        [ComImport, Guid("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ITaskbarList3
        {
            void HrInit();
            void AddTab(IntPtr hwnd);
            void DeleteTab(IntPtr hwnd);
            void ActivateTab(IntPtr hwnd);
            void SetActiveAlt(IntPtr hwnd);
            void MarkFullscreenWindow(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool full);
            void SetProgressValue(IntPtr hwnd, ulong done, ulong total);
            void SetProgressState(IntPtr hwnd, int flags);
        }

        [ComImport, Guid("56FDF344-FD6D-11d0-958A-006097C9A090"), ClassInterface(ClassInterfaceType.None)]
        class TaskbarList { }

        [StructLayout(LayoutKind.Sequential)]
        struct FLASHWINFO
        {
            public uint cbSize;
            public IntPtr hwnd;
            public uint dwFlags, uCount, dwTimeout;
        }

        [DllImport("user32.dll")]
        static extern bool FlashWindowEx(ref FLASHWINFO info);

        const int NoProgress = 0, Normal = 2, Error = 4;
        static ITaskbarList3 list;
        static bool broken;
        static int lastState = -1, lastPermille = -1;

        static ITaskbarList3 List
        {
            get
            {
                if (list == null && !broken)
                    try
                    {
                        list = (ITaskbarList3)new TaskbarList();
                        list.HrInit();
                    }
                    catch { broken = true; list = null; }
                return list;
            }
        }

        /// <summary>value 0..1 fills the button; below 0 clears it.</summary>
        public static void Progress(Form f, float value, bool failed = false)
        {
            var l = List;
            if (l == null || f == null || !f.IsHandleCreated) return;
            try
            {
                int state = value < 0 ? NoProgress : failed ? Error : Normal;
                if (state != lastState) { l.SetProgressState(f.Handle, state); lastState = state; }
                if (state == NoProgress) { lastPermille = -1; return; }
                int pm = (int)(Math.Max(0, Math.Min(1, value)) * 1000);
                if (pm != lastPermille) { l.SetProgressValue(f.Handle, (ulong)pm, 1000); lastPermille = pm; }
            }
            catch { broken = true; list = null; }
        }

        /// <summary>The taskbar button blinks until the window is brought forward (only when it is not in front).</summary>
        public static void Flash(Form f)
        {
            if (f == null || !f.IsHandleCreated || Form.ActiveForm == f) return;
            try
            {
                var info = new FLASHWINFO { hwnd = f.Handle, dwFlags = 0x2 | 0xC, uCount = 0, dwTimeout = 0 };   // TRAY | TIMERNOFG
                info.cbSize = (uint)Marshal.SizeOf(info);
                FlashWindowEx(ref info);
            }
            catch { }
        }
    }
}
