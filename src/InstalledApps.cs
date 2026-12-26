using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using Microsoft.Win32;

namespace Wisp
{
    enum AppKind { Win32, Store }

    class InstalledApp : IRowInfo, IIconRow, ICheckRow, ISortable
    {
        public IComparable SortKey(int column)
        {
            if (column == 2) return Size;
            if (column == 3) return InstallDate ?? DateTime.MinValue;
            return null;
        }

        public AppKind Kind;
        public string Name = "", Publisher = "", Version = "";
        public long Size = -1;
        public DateTime? InstallDate;
        public string Icon;              // key into the icon cache
        public string InstallLocation = "";
        public bool Checked { get; set; }
        public bool Checkable { get { return true; } }
        public string StatusText = "";
        public bool Failed;

        // Win32
        public RegistryHive Hive;
        public RegistryView View;
        public string KeyPath = "", KeyName = "";
        public string UninstallString = "", QuietUninstallString = "";
        public bool IsMsi;
        public string UserSid;           // per-user entry: whose (null for programs installed for everyone)
        public bool Broken;              // the uninstaller is gone: only forced removal helps
        public string ProductCode;       // Windows Installer product {GUID}, or null
        public bool Hidden;              // a system component or an entry without an uninstaller: Windows does not list it

        public bool Managed;             // the organization installs it by itself (Group Policy, Intune)

        // Removed not completely: still on the disk, but without an entry in the programs list
        public bool Orphan;
        public string Evidence = "";     // why it is listed: what of it still runs or is there
        public string BackupReg;         // the entry Wisp Cleaner removed earlier (.reg) — it can be brought back

        // Store
        public string PackageFullName = "", PackageFamilyName = "";
        /// <summary>Store: one row for the whole PC (seen as administrator); it is removed for everyone. UserSid is set only to remove it for one person.</summary>
        public bool Everyone;
        /// <summary>Store: the accounts that have it. Nobody: its files lie on the disk all the same.</summary>
        public List<string> Users = new List<string>();
        /// <summary>Store, to be removed for one person: others have it too, and may be working in it.</summary>
        public bool OthersHaveIt;
        /// <summary>Store: Windows gives it to every new account of this PC; null: it could not be asked.</summary>
        public bool? Provisioned;

        /// <summary>The people who have it, by name (accounts that are gone by their number).</summary>
        public IEnumerable<string> UserNames
        {
            get { return Users.Select(sid => { var u = UserProfiles.BySid(sid); return u != null ? u.Name : sid; }); }
        }

        /// <summary>The same Store app, to be removed for one person only.</summary>
        public InstalledApp ForOne(string sid)
        {
            var one = (InstalledApp)MemberwiseClone();
            one.UserSid = sid;
            one.OthersHaveIt = Users.Any(u => !string.Equals(u, sid, StringComparison.OrdinalIgnoreCase));
            one.Users = new List<string> { sid };
            one.Checked = false;
            one.StatusText = "";
            return one;
        }

        public RowKind RowKind { get { return Failed ? RowKind.Danger : RowKind.Normal; } }
        public string IconPath { get { return Icon; } }
        public string Sign { get { return Kind == AppKind.Store ? "@windows" : ""; } }
        public int Dot { get { return (Broken || Orphan) && !Failed ? 3 : 0; } }

        public UserProfile User { get { return UserProfiles.BySid(UserSid); } }

        public string KindText
        {
            get
            {
                var u = User;
                string who = u != null && UserProfiles.Many ? " · " + u.Name : "";
                if (Kind == AppKind.Store)
                {
                    if (Hidden && (Users.Count > 0 || !Everyone)) return L.T("Компонент Store", "Store component");
                    if (!Everyone || UserSid != null) return "Microsoft Store" + who;
                    if (Users.Count == 0) return "Microsoft Store" + L.T(" · ни у кого", " · nobody has it");
                    if (Users.Count > 1) return "Microsoft Store" + L.T(" · у ", " · ") + Users.Count + L.T(" польз.", " users");
                    return "Microsoft Store" + (UserProfiles.Many ? " · " + UserNames.First() : "");
                }
                if (Orphan) return L.T("Без записи", "No entry") + who;
                if (Hidden) return L.T("Компонент", "Component") + who;
                return L.T("Классическая", "Desktop") + who;
            }
        }

        public bool CanQuiet { get { return Kind == AppKind.Store || IsMsi || QuietUninstallString.Length > 0; } }

        /// <summary>
        /// Whether the program's own uninstaller can be run: it exists, and a per-user one belongs to the
        /// signed-in user or to this app's account (it cannot be started in another user's name).
        /// </summary>
        public bool CanRunUninstaller
        {
            get
            {
                if (Kind == AppKind.Store) return true;
                if (Broken || Orphan) return false;
                return UserSid == null || string.Equals(UserSid, Secure.ShellSid, StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(UserSid, Secure.SelfSid, StringComparison.OrdinalIgnoreCase);
            }
        }

        /// <summary>The uninstall entry as shown in regedit (WOW6432Node for 32-bit entries).</summary>
        public string RegistryPath { get { return Reg.Display(Hive, View, KeyPath + "\\" + KeyName); } }

        /// <summary>The entry is in the registry of a user who is not signed in (HKEY_USERS\WispUser_SID).</summary>
        public bool Offline { get { return Hive == RegistryHive.Users && KeyPath.StartsWith(UserHives.MountPrefix, StringComparison.OrdinalIgnoreCase); } }

        /// <summary>Whether the program is still there; true when it cannot be told (never "gone" on a failed look).</summary>
        public bool StillInstalled()
        {
            if (Kind == AppKind.Store) return StoreApps.IsInstalled(this) != false;
            if (Orphan) return !Secure.Gone(InstallLocation);
            try
            {
                // The entry of a user who is not signed in (now: they may have come or gone since the list was read): their
                // registry is loaded for the look.
                string path = UserHives.Online(KeyPath);
                bool closed = Offline && !UserHives.IsSignedIn(UserSid) || UserHives.SignedOut(Hive, KeyPath) != null;
                using (closed ? UserHives.Read(new[] { UserSid }) : null)
                {
                    if (closed)
                    {
                        if (UserHives.IsMounted(UserSid)) path = UserHives.MountPrefix + path;
                        else if (!UserHives.IsSignedIn(UserSid)) return true;   // cannot tell
                    }
                    using (var b = RegistryKey.OpenBaseKey(Hive, View))
                    using (var k = b.OpenSubKey(path + "\\" + KeyName))
                        return k != null;
                }
            }
            catch { return true; }
        }
    }

    /// <summary>Desktop programs from the Uninstall registry keys (both views, machine and user).</summary>
    static class Win32Apps
    {
        const string UninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        static readonly Regex KbName = new Regex(@"^KB\d+", RegexOptions.IgnoreCase);
        static readonly Regex Guid = new Regex(@"^\{[0-9A-F\-]{36}\}$", RegexOptions.IgnoreCase);

        /// <summary>
        /// Programs for everyone (both registry views), this account's own, and — as administrator —
        /// those of the other users who are signed in (their registry is loaded under HKEY_USERS).
        /// </summary>
        public static List<InstalledApp> Load()
        {
            // Users who are not signed in too: their registry is loaded while it is read.
            using (UserHives.LoadAll()) return LoadNow();
        }

        static List<InstalledApp> LoadNow()
        {
            var list = new List<InstalledApp>();
            var sources = new List<Tuple<RegistryHive, RegistryView, string, string>>
            {
                Tuple.Create(RegistryHive.LocalMachine, RegistryView.Registry64, "", (string)null),
                Tuple.Create(RegistryHive.LocalMachine, RegistryView.Registry32, "", (string)null),
            };
            foreach (var u in Reg.UserRoots())
                sources.Add(Tuple.Create(u.Hive, RegistryView.Registry64, u.Prefix, u.Sid));
            var byKey = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            Action<InstalledApp, string> add = (app, sid) =>
            {
                // The same program in both views or for everyone and this account is listed once; other users' own
                // copies are listed separately. A hidden component named like a visible program (the part a setup
                // bundle installs) stays too: it knows where the program lives.
                bool own = sid == null || string.Equals(sid, Secure.SelfSid, StringComparison.OrdinalIgnoreCase);
                string key = app.Name + "|" + app.Version + (own ? "" : "|" + sid) + (app.Hidden ? "|hidden" : "");
                if (!byKey.ContainsKey(key)) { byKey[key] = list.Count; list.Add(app); }
            };
            foreach (var src in sources)
            {
                try
                {
                    using (var b = RegistryKey.OpenBaseKey(src.Item1, src.Item2))
                    using (var root = b.OpenSubKey(src.Item3 + UninstallPath))
                    {
                        if (root == null) continue;
                        foreach (string name in root.GetSubKeyNames())
                        {
                            try
                            {
                                using (var k = root.OpenSubKey(name))
                                {
                                    var app = Read(k, name, Guid.IsMatch(name) ? name : null, src.Item1, src.Item2, src.Item4);
                                    if (app == null) continue;
                                    app.KeyPath = src.Item3 + UninstallPath;
                                    add(app, src.Item4);
                                }
                            }
                            catch { }
                        }
                    }
                }
                catch { }
            }
            PerUserMsi(add);
            var managed = Managed.Codes();
            if (managed.Count > 0) foreach (var a in list) a.Managed = a.ProductCode != null && managed.Contains(a.ProductCode);
            return list;
        }

        const string UserData = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Installer\UserData";

        /// <summary>
        /// Windows Installer packages installed "just for me": their entry is not under Uninstall at all, only in
        /// the installer's own data for that user (Windows' list reads it from there).
        /// </summary>
        static void PerUserMsi(Action<InstalledApp, string> add)
        {
            try
            {
                using (var ud = Reg.Open(RegistryHive.LocalMachine, RegistryView.Registry64, UserData))
                {
                    if (ud == null) return;
                    foreach (string sid in ud.GetSubKeyNames())
                    {
                        // Real accounts, local/domain and Entra ID; S-1-5-18: for everyone, listed above.
                        if (!sid.StartsWith("S-1-5-21-", StringComparison.OrdinalIgnoreCase) && !sid.StartsWith("S-1-12-1-", StringComparison.OrdinalIgnoreCase)) continue;
                        string products = UserData + "\\" + sid + @"\Products";
                        using (var root = Reg.Open(RegistryHive.LocalMachine, RegistryView.Registry64, products))
                        {
                            if (root == null) continue;
                            foreach (string packed in root.GetSubKeyNames())
                            {
                                try
                                {
                                    using (var k = root.OpenSubKey(packed + @"\InstallProperties"))
                                    {
                                        string code = Unpack(packed);
                                        var app = Read(k, packed, code, RegistryHive.LocalMachine, RegistryView.Registry64, sid);
                                        if (app == null) continue;
                                        app.KeyPath = products;      // the whole registration is the entry
                                        app.IsMsi = code != null;
                                        add(app, sid);
                                    }
                                }
                                catch { }
                            }
                        }
                    }
                }
            }
            catch { }
        }

        /// <summary>The installer's "packed" key name back to {GUID} (the same swaps undo themselves); null if it is not one.</summary>
        public static string Unpack(string p)
        {
            if (p == null || p.Length != 32 || !Regex.IsMatch(p, "^[0-9A-Fa-f]{32}$")) return null;
            Func<string, string> rev = s => new string(s.Reverse().ToArray());
            var sb = new StringBuilder(rev(p.Substring(0, 8)) + rev(p.Substring(8, 4)) + rev(p.Substring(12, 4)));
            for (int i = 16; i < 32; i += 2) sb.Append(p[i + 1]).Append(p[i]);
            string g = sb.ToString().ToUpperInvariant();
            return "{" + g.Substring(0, 8) + "-" + g.Substring(8, 4) + "-" + g.Substring(12, 4) + "-" + g.Substring(16, 4) + "-" + g.Substring(20) + "}";
        }

        [System.Runtime.InteropServices.DllImport("msi.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern int MsiQueryProductState(string product);

        /// <summary>
        /// True when the uninstaller surely cannot run: its file is gone from a local disk, or Windows
        /// Installer no longer knows the product.
        /// </summary>
        static bool IsBroken(InstalledApp app)
        {
            if (app.IsMsi)
            {
                // Per-user installs are known to the installer only in their user's own context.
                if (app.Hive != RegistryHive.LocalMachine || app.UserSid != null) return false;
                try { return MsiQueryProductState(app.ProductCode) == -1; } // INSTALLSTATE_UNKNOWN
                catch { return false; }
            }
            string cmd = app.QuietUninstallString.Length > 0 ? app.QuietUninstallString : app.UninstallString;
            return PathCheck.IsMissing(cmd, app.View == RegistryView.Registry32);   // values are already expanded for their user
        }

        /// <summary>A value with %VARS% expanded for the user whose registry it is (sid null: the machine's).</summary>
        static string Str(RegistryKey k, string name, string sid)
        {
            var v = k.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (v == null) return "";
            return v is string ? UserProfiles.Expand(((string)v).Trim(), sid).Trim() : v.ToString().Trim();
        }

        /// <summary>
        /// One entry. Updates are skipped; system components (parts of another program's installation) and
        /// entries without any uninstaller — Windows does not list either — come back as Hidden.
        /// </summary>
        static InstalledApp Read(RegistryKey k, string keyName, string productCode, RegistryHive hive, RegistryView view, string sid)
        {
            if (k == null) return null;
            Func<RegistryKey, string, string> Str = (key, value) => Win32Apps.Str(key, value, sid);
            string name = Str(k, "DisplayName");
            if (name.Length == 0) return null;
            if (Str(k, "ParentKeyName").Length > 0) return null;
            string release = Str(k, "ReleaseType");
            if (release.IndexOf("Update", StringComparison.OrdinalIgnoreCase) >= 0 || release.IndexOf("Hotfix", StringComparison.OrdinalIgnoreCase) >= 0) return null;
            if (KbName.IsMatch(keyName)) return null;
            string uninstall = Str(k, "UninstallString"), quiet = Str(k, "QuietUninstallString");
            bool msi = Str(k, "WindowsInstaller") == "1" && productCode != null;
            bool hidden = Str(k, "SystemComponent") == "1" || uninstall.Length == 0 && quiet.Length == 0 && !msi;

            var app = new InstalledApp
            {
                Kind = AppKind.Win32, Name = name, Publisher = Str(k, "Publisher"), Version = Str(k, "DisplayVersion"),
                Hive = hive, View = view, KeyPath = UninstallPath, KeyName = keyName, ProductCode = productCode,
                UninstallString = uninstall, QuietUninstallString = quiet, IsMsi = msi, UserSid = sid, Hidden = hidden,
                InstallLocation = Str(k, "InstallLocation").Trim('"'),
            };
            object est = k.GetValue("EstimatedSize");
            if (est is int && (int)est > 0) app.Size = (int)est * 1024L;
            DateTime d;
            if (DateTime.TryParseExact(Str(k, "InstallDate"), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) app.InstallDate = d;
            string icon = Str(k, "DisplayIcon");
            if (icon.Length == 0)
            {
                string exe = SplitCommand(uninstall.Length > 0 ? uninstall : quiet).Item1;
                if (exe.Length > 0 && !Path.GetFileName(exe).Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase)) icon = exe;
            }
            app.Icon = icon.Length > 0 ? icon : null;
            app.Broken = uninstall.Length == 0 && quiet.Length == 0 && !msi || IsBroken(app);
            return app;
        }

        /// <summary>Icon for a DisplayIcon value ("path,index", quoted or not).</summary>
        public static System.Drawing.Bitmap LoadIcon(string displayIcon)
        {
            string s = Environment.ExpandEnvironmentVariables(displayIcon.Trim());
            int index = 0;
            int comma = s.LastIndexOf(',');
            if (comma > 0 && int.TryParse(s.Substring(comma + 1).Trim(), out index)) s = s.Substring(0, comma);
            s = s.Trim().Trim('"');
            if (!Drives.HasFile(s)) return null;
            if (s.EndsWith(".ico", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    using (var ico = new System.Drawing.Icon(s, 32, 32)) return ico.ToBitmap();
                }
                catch { }
            }
            return Native.GetIcon(s, index) ?? Native.GetSmallIcon(s);
        }

        /// <summary>Splits a command line into the executable and its arguments (paths with spaces, quotes, env vars).</summary>
        public static Tuple<string, string> SplitCommand(string command)
        {
            string s = Environment.ExpandEnvironmentVariables((command ?? "").Trim());
            if (s.Length == 0) return Tuple.Create("", "");
            if (s.StartsWith("\""))
            {
                int end = s.IndexOf('"', 1);
                if (end < 0) return Tuple.Create(s.Trim('"'), "");
                return Tuple.Create(s.Substring(1, end - 1), s.Substring(end + 1).Trim());
            }
            int idx = -1;
            while (true)
            {
                idx = s.IndexOf(' ', idx + 1);
                string cand = idx < 0 ? s : s.Substring(0, idx);
                if (Drives.HasFile(cand)) return Tuple.Create(cand, idx < 0 ? "" : s.Substring(idx + 1).Trim());
                if (cand.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    return Tuple.Create(cand, idx < 0 ? "" : s.Substring(idx + 1).Trim());
                if (idx < 0) break;
            }
            int sp = s.IndexOf(' ');
            return sp > 0 ? Tuple.Create(s.Substring(0, sp), s.Substring(sp + 1).Trim()) : Tuple.Create(s, "");
        }

        /// <summary>
        /// Uninstalls one program and waits for it to finish. Quiet when the program supports it
        /// (MSI, QuietUninstallString), otherwise its own uninstaller window is shown. Removed only when the
        /// program is gone afterwards; StillRunning when the uninstaller (or what it started) still runs after
        /// Stop or the time limit — then nothing is known yet; Failed with Windows' reason otherwise.
        /// </summary>
        public static UninstallOutcome Uninstall(InstalledApp app, Func<bool> cancel, out string reason)
        {
            reason = null;
            if (!app.CanRunUninstaller) return UninstallOutcome.Failed;
            string exe, args;
            bool interactive = false;
            if (app.IsMsi)
            {
                exe = "msiexec.exe";
                args = "/x " + app.ProductCode + " /qn /norestart";
            }
            else if (app.QuietUninstallString.Length > 0)
            {
                var c = SplitCommand(app.QuietUninstallString);
                exe = c.Item1;
                args = c.Item2;
            }
            else
            {
                var c = SplitCommand(app.UninstallString);
                exe = c.Item1;
                args = c.Item2;
                interactive = true;
                // "MsiExec /I{GUID}" opens the repair/remove wizard; /X goes straight to removal.
                if (Path.GetFileName(exe).Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase))
                    args = Regex.Replace(args, @"/I\s*\{", "/X{", RegexOptions.IgnoreCase);
            }

            exe = Secure.Tool(exe);
            bool msi = Path.GetFileName(exe).Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase);
            var total = Stopwatch.StartNew();
            using (var job = new ProcessJob())
            {
                int code = 0;
                for (int attempt = 0; ; attempt++)
                {
                    IntPtr h = Start(app, exe, args, interactive);
                    try
                    {
                        job.Add(h);
                        // Waits for the uninstaller itself; Stop leaves it running, and the program as "not known yet".
                        while (!ProcessJob.Exited(h, 500))
                        {
                            if (cancel != null && cancel()) return UninstallOutcome.StillRunning;
                            if (!interactive && total.Elapsed > TimeSpan.FromMinutes(30)) return UninstallOutcome.StillRunning;
                        }
                        code = ProcessJob.ExitCode(h);
                    }
                    finally { ProcessJob.Close(h); }
                    // 1618: another installation is running (Windows Update, a previous msiexec still finishing) — wait and retry.
                    if (msi && code == 1618 && attempt < 8)
                    {
                        for (int i = 0; i < 20; i++)
                        {
                            if (cancel != null && cancel()) return UninstallOutcome.Failed;
                            System.Threading.Thread.Sleep(500);
                        }
                        continue;
                    }
                    break;
                }
                // What the uninstaller started (a copy of itself in %TEMP%, a setup.exe) is waited for too.
                while (job.Active > 0)
                {
                    if (cancel != null && cancel()) return UninstallOutcome.StillRunning;
                    if (!interactive && total.Elapsed > TimeSpan.FromMinutes(30)) return UninstallOutcome.StillRunning;
                    System.Threading.Thread.Sleep(500);
                }
                // Many uninstallers (NSIS, Inno) copy themselves to %TEMP% and may leave the job: wait for the entry
                // to disappear while such helper processes run, or a few seconds for quiet removals.
                var sw = Stopwatch.StartNew();
                while (app.StillInstalled())
                {
                    if (cancel != null && cancel()) return UninstallOutcome.StillRunning;
                    bool helpers = UninstallerHelpersRunning();
                    if (!helpers && sw.ElapsedMilliseconds > (interactive ? 8000 : 15000)) break;
                    if (sw.Elapsed > TimeSpan.FromMinutes(30)) return UninstallOutcome.StillRunning;
                    System.Threading.Thread.Sleep(500);
                }
                if (!app.StillInstalled()) return UninstallOutcome.Removed;
                if (msi && (code == 1602 || code == 1223)) reason = L.T("удаление отменено", "the removal was cancelled");
                else if (code != 0 && code != 3010 && code != 1641)
                    reason = (msi ? "msiexec: " : L.T("код выхода ", "exit code ")) + code +
                             (msi ? " — " + new System.ComponentModel.Win32Exception(code).Message : "");
                else reason = L.T("программа осталась в списке", "the program is still in the list");
                return UninstallOutcome.Failed;
            }
        }

        /// <summary>Starts the uninstaller as the right account; returns its process handle (the caller closes it).</summary>
        static IntPtr Start(InstalledApp app, string exe, string args, bool interactive)
        {
            if (app.UserSid != null && string.Equals(app.UserSid, Secure.ShellSid, StringComparison.OrdinalIgnoreCase))
            {
                // A per-user entry can be written without administrator rights: never run it elevated — unless the
                // uninstaller itself demands it (740) and the signed-in user is this very administrator.
                try { return Secure.StartAsUser(exe, args, true); }
                catch (System.ComponentModel.Win32Exception ex)
                {
                    if (ex.NativeErrorCode != 740 || !string.Equals(Secure.SelfSid, Secure.ShellSid, StringComparison.OrdinalIgnoreCase)) throw;
                }
            }
            // This app's own account (its entry, its rights) or the machine's. Programs of other users never get here
            // (CanRunUninstaller).
            using (var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = !interactive }))
            {
                if (p == null) throw new InvalidOperationException(L.T("деинсталлятор не запустился", "the uninstaller did not start"));
                return ProcessJob.Open(p.Id);
            }
        }

        static bool UninstallerHelpersRunning()
        {
            try
            {
                foreach (var p in Process.GetProcesses())
                {
                    string n = p.ProcessName;
                    if (n.StartsWith("Au_", StringComparison.OrdinalIgnoreCase) || n.StartsWith("Un_", StringComparison.OrdinalIgnoreCase) ||
                        n.StartsWith("unins", StringComparison.OrdinalIgnoreCase) || n.StartsWith("uninst", StringComparison.OrdinalIgnoreCase) ||
                        n.Equals("msiexec", StringComparison.OrdinalIgnoreCase) && p.SessionId != 0 ||
                        n.Equals("_iu14D2N", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            catch { }
            return false;
        }
    }

    enum UninstallOutcome { Removed, Failed, StillRunning }

    /// <summary>
    /// The uninstaller and whatever it starts, so the wait lasts until all of them have ended (a job object; nothing
    /// is ended when it closes).
    /// </summary>
    class ProcessJob : IDisposable
    {
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern IntPtr CreateJobObject(IntPtr attrs, string name);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool QueryInformationJobObject(IntPtr job, int infoClass, out JOBOBJECT_BASIC_ACCOUNTING_INFORMATION info, int size, IntPtr returned);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern uint WaitForSingleObject(IntPtr h, uint ms);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetExitCodeProcess(IntPtr h, out int code);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

        [StructLayout(LayoutKind.Sequential)]
        struct JOBOBJECT_BASIC_ACCOUNTING_INFORMATION
        {
            public long TotalUserTime, TotalKernelTime, ThisPeriodTotalUserTime, ThisPeriodTotalKernelTime;
            public uint TotalPageFaultCount, TotalProcesses, ActiveProcesses, TotalTerminatedProcesses;
        }

        IntPtr job;
        bool any;

        public ProcessJob() { job = CreateJobObject(IntPtr.Zero, null); }

        /// <summary>Adds a started process (it needs SET_QUOTA and TERMINATE access; otherwise only the process itself is waited for).</summary>
        public void Add(IntPtr process)
        {
            if (job != IntPtr.Zero && process != IntPtr.Zero && AssignProcessToJobObject(job, process)) any = true;
        }

        /// <summary>Processes of the job still running (0 when none were added).</summary>
        public int Active
        {
            get
            {
                if (!any || job == IntPtr.Zero) return 0;
                JOBOBJECT_BASIC_ACCOUNTING_INFORMATION info;
                return QueryInformationJobObject(job, 1 /* JobObjectBasicAccountingInformation */, out info,
                    Marshal.SizeOf(typeof(JOBOBJECT_BASIC_ACCOUNTING_INFORMATION)), IntPtr.Zero) ? (int)info.ActiveProcesses : 0;
            }
        }

        /// <summary>A handle to wait on, read the exit code of and put in a job.</summary>
        public static IntPtr Open(int pid)
        {
            // SYNCHRONIZE | PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_SET_QUOTA | PROCESS_TERMINATE
            IntPtr h = OpenProcess(0x00100000 | 0x1000 | 0x0100 | 0x0001, false, pid);
            if (h == IntPtr.Zero) h = OpenProcess(0x00100000 | 0x1000, false, pid);
            return h;
        }

        public static bool Exited(IntPtr h, int waitMs)
        {
            return h == IntPtr.Zero || WaitForSingleObject(h, (uint)waitMs) != 0x102 /* WAIT_TIMEOUT */;
        }

        public static int ExitCode(IntPtr h)
        {
            int code;
            return h != IntPtr.Zero && GetExitCodeProcess(h, out code) ? code : 0;
        }

        public static void Close(IntPtr h)
        {
            if (h != IntPtr.Zero) CloseHandle(h);
        }

        public void Dispose()
        {
            if (job != IntPtr.Zero) CloseHandle(job);
            job = IntPtr.Zero;
        }
    }

    /// <summary>
    /// What stays installed, for removals to keep away from: every folder another program lives in (its
    /// InstallLocation and the folders of its uninstaller and icon) and the names its settings go under.
    /// </summary>
    class Keep
    {
        public readonly List<string> Folders = new List<string>();   // normalized, ending with "\"
        public readonly HashSet<string> Names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public static Keep From(IEnumerable<InstalledApp> staying)
        {
            var k = new Keep();
            string win = FileOps.Norm(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            foreach (var a in staying)
            {
                k.Names.Add(Leftovers.CleanName(a.Name));
                var dirs = new List<string>();
                if (a.InstallLocation.Length > 0) dirs.Add(a.InstallLocation);
                foreach (string cmd in new[] { a.UninstallString, a.QuietUninstallString, a.Icon })
                {
                    string exe = PathCheck.ExePath(cmd);
                    if (string.IsNullOrEmpty(exe)) continue;
                    try { dirs.Add(Path.GetDirectoryName(exe)); } catch { }
                }
                foreach (string d in dirs)
                {
                    try
                    {
                        if (string.IsNullOrEmpty(d) || d.IndexOf('%') >= 0 || d.Length < 4) continue;
                        string n = FileOps.Norm(d.Trim('"'));
                        // Program Files itself, a profile or Windows says nothing about one program.
                        if (n.StartsWith(win, StringComparison.OrdinalIgnoreCase) || !FileOps.IsSafeRoot(n)) continue;
                        if (!k.Folders.Contains(n, StringComparer.OrdinalIgnoreCase)) k.Folders.Add(n);
                    }
                    catch { }
                }
            }
            return k;
        }

        /// <summary>Another program lives in this folder, or the folder lies inside another program's.</summary>
        public bool Touches(string folder)
        {
            string n = FileOps.Norm(folder);
            return Folders.Any(o => o.StartsWith(n, StringComparison.OrdinalIgnoreCase) || n.StartsWith(o, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Another program lives inside this folder (it cannot be offered at all).</summary>
        public bool Contains(string folder)
        {
            string n = FileOps.Norm(folder);
            return Folders.Any(o => o.StartsWith(n, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>What a removed program may have left behind: its folders and registry keys.</summary>
    static class Leftovers
    {
        static readonly HashSet<string> generic = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Microsoft", "Microsoft Corporation", "Windows", "Common Files", "Google", "Intel", "NVIDIA", "NVIDIA Corporation", "AMD",
            "Mozilla", "Package Cache", "Temp", "Programs", "Packages", "Apple", "Adobe", "Oracle", "Java", "Classes", "Policies",
            "Wow6432Node", "Clients", "RegisteredApplications", "Software", "Microsoft Office", "Windows Kits", "dotnet", "Realtek",
        };

        /// <summary>Folders shared by many programs: never taken as one program's folder.</summary>
        static readonly HashSet<string> shared = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "InstallShield Installation Information", "Package Cache", "Common Files", "Program Files", "Program Files (x86)",
            "ProgramData", "Users", "Windows", "Microsoft", "Installer", "Downloaded Installations", "Uninstall Information",
            "Programs", "Apps", "Tools", "Games", "Software", "Setup", "Temp", "AppData", "Local", "Roaming", "LocalLow",
        };

        public static string CleanName(string name)
        {
            string s = Regex.Replace(name ?? "", @"\s*\([^)]*\)", "");
            s = Regex.Replace(s, @"\s+v?\d+([\.\-]\d+)*.*$", "");
            s = Regex.Replace(s, @"\s+(x64|x86|64-bit|32-bit)$", "", RegexOptions.IgnoreCase);
            return s.Trim().TrimEnd('-', ',', '.').Trim();
        }

        static string CleanPublisher(string pub)
        {
            string s = Regex.Replace(pub ?? "", @",?\s+(Inc\.?|LLC|Ltd\.?|GmbH|Corporation|Corp\.?|Co\.?|Limited|s\.r\.o\.|SA|AG)$", "", RegexOptions.IgnoreCase);
            return s.Trim().TrimEnd(',', '.').Trim();
        }

        static bool Usable(string name)
        {
            return !string.IsNullOrEmpty(name) && name.Trim('.', ' ').Length >= 3 && !name.Contains("..") && !generic.Contains(name) &&
                   name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) < 0;
        }

        static IEnumerable<string> Words(string s)
        {
            return Regex.Split(s ?? "", @"[^\p{L}\p{N}]+").Where(w => w.Length > 0);
        }

        /// <summary>True when a folder name shares a word (3+ letters) with the program's name or publisher (a loose match).</summary>
        public static bool LooksLike(string folder, string name, string publisher)
        {
            if (string.IsNullOrEmpty(folder) || generic.Contains(folder) || shared.Contains(folder)) return false;
            var words = Words((name ?? "") + " " + (publisher ?? "")).Where(w => w.Length >= 3 && !generic.Contains(w));
            return words.Any(w => folder.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        /// <summary>
        /// A strict match, enough to tick a folder: the folder name is the program's name, or shares a whole
        /// word of 4+ letters with it ("WispFakeApp" ~ "WispFakeApp Test 1.0"); never a shared folder.
        /// </summary>
        public static bool NamedAfter(string folder, string appName)
        {
            if (string.IsNullOrEmpty(folder) || generic.Contains(folder) || shared.Contains(folder)) return false;
            string clean = CleanName(appName);
            if (string.Equals(folder, clean, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(folder.Replace(" ", ""), clean.Replace(" ", ""), StringComparison.OrdinalIgnoreCase)) return true;
            var mine = new HashSet<string>(Words(clean).Where(w => w.Length >= 4 && !generic.Contains(w)), StringComparer.OrdinalIgnoreCase);
            return Words(folder).Any(w => mine.Contains(w));
        }

        public static bool IsShared(string folder)
        {
            return shared.Contains(folder ?? "") || generic.Contains(folder ?? "");
        }

        /// <summary>
        /// Candidates for one removed program. Nothing containing a folder of a program that stays is offered;
        /// a folder or key under a name another installed program also uses ("Python 3.11" and "Python 3.12"
        /// both clean to "Python") is listed but not ticked. Data of other users is listed unticked; for a
        /// program installed for one user only, only that user's profile and registry are looked at.
        /// </summary>
        public static List<Leftover> Find(InstalledApp app, Keep keep)
        {
            var found = new List<Leftover>();
            if (app.Kind == AppKind.Store) return OfStore(app);
            var names = new List<string>();
            string clean = CleanName(app.Name);
            if (Usable(clean)) names.Add(clean);
            string loc = app.InstallLocation.TrimEnd('\\');
            if (loc.Length > 0 && loc.IndexOf('%') < 0)
            {
                string leaf = System.IO.Path.GetFileName(loc);
                if (Usable(leaf) && !IsShared(leaf) && !names.Contains(leaf, StringComparer.OrdinalIgnoreCase)) names.Add(leaf);
            }
            string pub = CleanPublisher(app.Publisher);
            if (!Usable(pub) || IsShared(pub)) pub = "";
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Whose data: the program's own user, or — for a program installed for everyone — the signed-in
            // user and this account ticked, everyone else's listed unticked.
            var owner = UserProfiles.BySid(app.UserSid);
            var profiles = app.UserSid != null ? (owner != null ? new List<UserProfile> { owner } : new List<UserProfile>()) : UserProfiles.All;
            Func<UserProfile, bool> mine = u => app.UserSid != null || u.IsShell || u.IsSelf;

            Action<string, string, bool, string> addDir = (dir, reason, tick, user) =>
            {
                try
                {
                    if (!Drives.HasDir(dir) || !FileOps.IsSafeRoot(dir) || !seen.Add(FileOps.Norm(dir))) return;
                    if (!LooksLike(System.IO.Path.GetFileName(dir.TrimEnd('\\')), app.Name, app.Publisher)) return;
                    if (keep.Contains(dir)) return;
                    string leaf = System.IO.Path.GetFileName(dir.TrimEnd('\\'));
                    bool sharedName = keep.Names.Contains(leaf);
                    found.Add(new Leftover
                    {
                        Kind = LeftoverKind.Folder, Path = dir, Size = FileOps.DirSize(dir), App = app.Name,
                        Reason = sharedName ? Leftover.R("Имя есть и у другой программы", "Another program uses this name")
                               : (user != null ? Leftover.R("Данные пользователя ", "Data of user ") + user : reason),
                        Checked = tick && !sharedName && !keep.Touches(dir),
                    });
                }
                catch { }
            };
            if (loc.Length > 0 && loc.IndexOf('%') < 0)
                addDir(loc, Leftover.R("Папка программы", "Program folder"), NamedAfter(System.IO.Path.GetFileName(loc), app.Name), null);

            // Program folders and shared data (for programs installed for everyone), then each profile's AppData.
            if (app.UserSid == null)
                foreach (string b in new[]
                {
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                }.Where(x => !string.IsNullOrEmpty(x)).Distinct(StringComparer.OrdinalIgnoreCase))
                    foreach (string n in names)
                    {
                        addDir(System.IO.Path.Combine(b, n), Leftover.R("Данные программы", "Program data"), true, null);
                        if (pub.Length > 0) addDir(System.IO.Path.Combine(b, pub, n), Leftover.R("Данные программы", "Program data"), true, null);
                    }
            foreach (var u in profiles)
                foreach (string b in new[] { u.Roaming, u.Local, System.IO.Path.Combine(u.Dir, @"AppData\LocalLow") })
                    foreach (string n in names)
                    {
                        string user = mine(u) ? null : u.Name;
                        addDir(System.IO.Path.Combine(b, n), Leftover.R("Данные программы", "Program data"), mine(u), user);
                        if (pub.Length > 0) addDir(System.IO.Path.Combine(b, pub, n), Leftover.R("Данные программы", "Program data"), mine(u), user);
                    }

            // Settings in the registry: for everyone (both views) and in the loaded user registries.
            var roots = new List<Tuple<RegistryHive, RegistryView, string, UserProfile, bool>>();
            if (app.UserSid == null)
            {
                roots.Add(Tuple.Create(RegistryHive.LocalMachine, RegistryView.Registry64, "", (UserProfile)null, true));
                roots.Add(Tuple.Create(RegistryHive.LocalMachine, RegistryView.Registry32, "", (UserProfile)null, true));
            }
            foreach (var r in Reg.UserRoots())
            {
                if (app.UserSid != null && !string.Equals(r.Sid, app.UserSid, StringComparison.OrdinalIgnoreCase)) continue;
                var u = UserProfiles.BySid(r.Sid);
                bool tick = u == null ? app.UserSid != null : mine(u);
                roots.Add(Tuple.Create(r.Hive, RegistryView.Registry64, r.Prefix, u, tick));
            }
            foreach (string n in names)
                foreach (var r in roots)
                {
                    bool tick = r.Item5 && !keep.Names.Contains(n);
                    string user = r.Item5 || r.Item4 == null ? null : r.Item4.Name;
                    AddKey(found, seen, app, r.Item1, r.Item2, r.Item3 + @"SOFTWARE\" + n, tick, user);
                    if (pub.Length > 0) AddKey(found, seen, app, r.Item1, r.Item2, r.Item3 + @"SOFTWARE\" + pub + @"\" + n, tick, user);
                }
            return found;
        }

        /// <summary>
        /// What a removed Store app left: its own folder in the profiles of those it was removed for, wherever its data was kept.
        /// Nothing goes by a likeness of names here: the folder bears the family name of the package, which is only this app's.
        /// </summary>
        static List<Leftover> OfStore(InstalledApp app)
        {
            var found = new List<Leftover>();
            string family = app.PackageFamilyName;
            if (!Regex.IsMatch(family, @"^[\w.\-]+_[0-9a-z]{13}$", RegexOptions.IgnoreCase)) return found;
            if (StoreApps.IsInstalled(app) != false) return found;
            Action<string, UserProfile> add = (dir, u) =>
            {
                try
                {
                    if (!Drives.IsLocal(dir) || !Directory.Exists(dir) || !FileOps.IsSafeRoot(dir)) return;
                    found.Add(new Leftover
                    {
                        Kind = LeftoverKind.Folder, Path = dir, Size = FileOps.DirSize(dir), App = app.Name, Checked = true,
                        Reason = u == null || !UserProfiles.Many ? Leftover.R("Данные приложения", "App data") : Leftover.R("Данные пользователя ", "Data of user ") + u.Name,
                    });
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            };
            string only = app.UserSid ?? (app.Everyone ? null : Secure.SelfSid);
            foreach (var u in UserProfiles.All)
            {
                if (only != null && !string.Equals(u.Sid, only, StringComparison.OrdinalIgnoreCase)) continue;
                add(System.IO.Path.Combine(u.Local, "Packages", family), u);
                add(System.IO.Path.Combine(u.Local, @"Microsoft\WindowsApps", family), u);
                foreach (var d in Drives.All()) add(System.IO.Path.Combine(d.Root, "WpSystem", u.Sid, @"AppData\Local\Packages", family), u);
            }
            return found;
        }

        static void AddKey(List<Leftover> found, HashSet<string> seen, InstalledApp app, RegistryHive hive, RegistryView view, string sub, bool tick, string user)
        {
            try
            {
                using (var key = Reg.Open(hive, view, sub))
                {
                    if (key == null) return;
                    string display = Reg.Display(hive, view, sub);
                    if (!seen.Add(display)) return;
                    found.Add(new Leftover
                    {
                        Kind = LeftoverKind.RegKey, Path = display, Hive = hive, View = view, SubKey = sub, App = app.Name,
                        Reason = user != null ? Leftover.R("Настройки пользователя ", "Settings of user ") + user : Leftover.R("Настройки в реестре", "Registry settings"),
                        Checked = tick,
                    });
                }
            }
            catch { }
        }
    }
}
