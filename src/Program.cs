using System;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace Wisp
{
    static class Program
    {
        /// <summary>
        /// Name of the single-instance lock and of the "show" message. The test build
        /// (WispCleaner.dev.exe) has its own, so it never touches a running release copy.
        /// </summary>
        public static readonly string Instance =
            System.IO.Path.GetFileNameWithoutExtension(Application.ExecutablePath).EndsWith(".dev", StringComparison.OrdinalIgnoreCase)
                ? "WispCleaner.Dev" : "WispCleaner";

        [DllImport("user32.dll")]
        static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll")]
        static extern bool SetDefaultDllDirectories(uint flags);

        /// <summary>
        /// WispCleaner.exe          - open the window
        /// WispCleaner.exe /tray    - start hidden in the tray (used by start-with-Windows)
        /// WispCleaner.exe /clean   - clean the checked categories silently and exit
        /// WispCleaner.exe /tab:N   - open on tab N (1..4); brings up a running instance on that tab
        /// </summary>
        [STAThread]
        static int Main(string[] args)
        {
            // Elevated process: DLLs that LoadLibrary is asked for by name come from System32 only
            // (a DLL planted next to the exe, e.g. in Downloads, is never picked up).
            try { SetDefaultDllDirectories(0x800 /* LOAD_LIBRARY_SEARCH_SYSTEM32 */); } catch (EntryPointNotFoundException) { }

            bool tray = args.Any(a => a.Equals("/tray", StringComparison.OrdinalIgnoreCase));
            bool clean = args.Any(a => a.Equals("/clean", StringComparison.OrdinalIgnoreCase));
            int tab = 0;
            foreach (string a in args)
                if (a.StartsWith("/tab:", StringComparison.OrdinalIgnoreCase)) int.TryParse(a.Substring(5), out tab);

            // A failure on a background thread ends the program: it says why instead of just disappearing.
            if (!clean)
                AppDomain.CurrentDomain.UnhandledException += (s, e) =>
                {
                    var ex = e.ExceptionObject as Exception;
                    UserHives.LetGo();   // (first: the message may wait for hours)
                    if (ex != null) MessageBox.Show(ex.Message + "\n\n" + ex.GetType().Name + ": " + (ex.StackTrace ?? "").Split('\n')[0].Trim(), "Wisp Cleaner", MessageBoxButtons.OK, MessageBoxIcon.Error);
                };

            Settings.Load();
            L.Init();
            if (Settings.Unread)
            {
                // Without the settings the folders to leave alone are not known: nothing is cleaned blindly.
                if (!clean && !tray)
                    MessageBox.Show(L.T("Файл настроек занят другой программой. Попробуйте запустить ещё раз:\n", "The settings file is in use by another program. Try starting again:\n") + Settings.IniPath,
                        "Wisp Cleaner", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return 1;
            }

            if (clean)
            {
                var r = Cleaner.RunUnattended();
                if (r.Freed > 0) History.Add(HistoryKind.Auto, r.Freed, string.Join(", ", r.Items));
                // Counts as the last auto-clean, so the tray does not clean again right after.
                Settings.LastAuto = DateTime.Now;
                Settings.Save();
                return 0;
            }

            bool first;
            using (var mutex = new Mutex(true, @"Local\" + Instance + ".SingleInstance", out first))
            {
                if (!first)
                {
                    // Already running (perhaps hidden in the tray): bring that window up instead.
                    if (!tray) PostMessage((IntPtr)0xFFFF /* HWND_BROADCAST */, MainForm.ShowMessage, (IntPtr)tab, IntPtr.Zero);
                    return 0;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                MainForm form = null;
                bool telling = false;
                Application.ThreadException += (s, e) =>
                {
                    // One at a time: an error in painting would open a window on every frame.
                    if (telling) return;
                    telling = true;
                    try { ThemedDialog.Info(form != null && form.IsHandleCreated && form.Visible && !form.IsDisposed ? form : null, L.T("Ошибка", "Error"), e.Exception.Message, true); }
                    catch (InvalidOperationException) { }   // (no desktop to show it on: a service or a remote shell)
                    finally { telling = false; }
                };

                float scale;
                using (var g = Graphics.FromHwnd(IntPtr.Zero)) scale = g.DpiX / 96f;
                Theme.Init(scale);
                Autostart.RememberSelf();
                Settings.Saved = () => { if (Settings.Autostart) Autostart.CopySettings(); };
                if (Settings.Autostart) new Thread(Autostart.Refresh) { IsBackground = true }.Start();

                // Started from the tray task while auto-clean is off: nothing to do in the background.
                if (tray && !Settings.AutoClean) return 0;
                ThreadPool.QueueUserWorkItem(_ => Composer.Warm());
                // While the window is being built, the code its first pictures need.
                Ahead.Compile(typeof(CleanRing), typeof(TabBar), typeof(TaskBar), typeof(StatusLine), typeof(Signs), typeof(FlatButton), typeof(Transition), typeof(Composer), typeof(CategoryList), typeof(DriveLine), typeof(CleanPage));
                form = new MainForm(tray);
                if (tab >= 1 && tab <= 4) form.StartTab = tab - 1;
                FullText.Start();
                Application.Run(form);
            }
            return 0;
        }
    }
}
