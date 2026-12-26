using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Wisp
{
    /// <summary>
    /// The registry of users who are not signed in. Their programs installed "for me" live in their own
    /// registry, which is a closed file (NTUSER.DAT) while they are away — on a shared or domain PC that is most
    /// users. As administrator such a file is loaded under HKEY_USERS\WispUser_&lt;SID&gt; only for as long as a
    /// list is read or a removal runs, and unloaded right after: a user signing in while their file is loaded
    /// elsewhere would get a temporary profile. Mounts are counted (nested scopes share one), never made for a
    /// user who is signed in, released at exit and on a crash, and stale ones from an earlier run are unloaded
    /// at the first use. An unload that fails (someone holds a key open) is retried until it succeeds.
    /// <para>
    /// To READ, a copy of the file is loaded, never the file itself: nobody signing in at that moment finds it taken, and
    /// it stays as it was. Loading the file itself also gives it a new date, and by that date a domain decides whether the
    /// server's copy of a roaming profile or this one is newer (and a policy, which profiles are old enough to delete).
    /// To CHANGE something the file itself is loaded, and given its old date back afterwards.
    /// </para>
    /// </summary>
    static class UserHives
    {
        public const string MountPrefix = "WispUser_";

        class Mount
        {
            public string Sid;
            public int Count;
            public bool Classes;
            /// <summary>The folder with the copies that are loaded; null: the user's own files are.</summary>
            public string Copy;
            /// <summary>Says to other Wisp Cleaners that this one lives and has it: Windows drops it with the process, however that ends.</summary>
            public System.Threading.EventWaitHandle Sign;
            /// <summary>The user's own files and the dates they had.</summary>
            public readonly Dictionary<string, DateTime> Dates = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            /// <summary>The threads that have it.</summary>
            public readonly List<int> Holders = new List<int>();
        }

        const string CopyPrefix = "WispCleaner hives ";

        static string CopyHome { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp"); } }

        /// <summary>A folder for copies that only administrators and the system can open: a registry file holds a person's secrets.</summary>
        static string NewCopyFolder()
        {
            string dir = Path.Combine(CopyHome, CopyPrefix + Guid.NewGuid().ToString("N"));
            var sec = new System.Security.AccessControl.DirectorySecurity();
            sec.SetAccessRuleProtection(true, false);
            sec.SetOwner(new System.Security.Principal.SecurityIdentifier("S-1-5-32-544"));
            foreach (string sid in new[] { "S-1-5-18", "S-1-5-32-544" })
                sec.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(new System.Security.Principal.SecurityIdentifier(sid),
                    System.Security.AccessControl.FileSystemRights.FullControl, System.Security.AccessControl.InheritanceFlags.ContainerInherit | System.Security.AccessControl.InheritanceFlags.ObjectInherit,
                    System.Security.AccessControl.PropagationFlags.None, System.Security.AccessControl.AccessControlType.Allow));
            Directory.CreateDirectory(dir, sec);
            return dir;
        }

        /// <summary>
        /// Deletes a folder with copies. Anyone may make a folder of that name in Windows\Temp, or a link to another place: only
        /// one that administrators alone can change is touched, file by file, each checked to lie where it seems to.
        /// </summary>
        static void DropCopy(string dir)
        {
            for (int i = 0; i < 5; i++)
            {
                if (Secure.Gone(dir) || !Secure.OnlyAdminsCanChange(dir)) return;
                try
                {
                    string final = Secure.FinalPath(dir), home = Secure.FinalPath(CopyHome);
                    foreach (string f in Directory.GetFiles(dir)) Secure.Delete(f, final);
                    if (Secure.Delete(dir, home)) return;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                System.Threading.Thread.Sleep(100);
            }
        }

        /// <summary>A registry file and the logs with its last changes, copied; null when it cannot be read now.</summary>
        static string CopyHive(string file, string dir)
        {
            try
            {
                string to = Path.Combine(dir, Path.GetFileName(file));
                File.Copy(file, to, true);
                foreach (string log in new[] { ".LOG1", ".LOG2" }) if (File.Exists(file + log)) File.Copy(file + log, to + log, true);
                return to;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        /// <summary>
        /// Enough of the system disk stays free when these are copied. (Without room the user is told of as not read. Their own
        /// file is never loaded just to look: signing in at that moment, they would get a temporary profile.)
        /// </summary>
        static long spare = 100L << 20;

        static bool RoomFor(params string[] files)
        {
            try
            {
                long need = spare;
                foreach (string f in files)
                    foreach (string x in new[] { f, f + ".LOG1", f + ".LOG2" })
                        if (f != null && File.Exists(x)) need += new FileInfo(x).Length;
                return new DriveInfo(Path.GetPathRoot(CopyHome)).AvailableFreeSpace > need;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        static void GiveDatesBack(Mount m)
        {
            foreach (var kv in m.Dates)
                try { if (File.GetLastWriteTimeUtc(kv.Key) != kv.Value) File.SetLastWriteTimeUtc(kv.Key, kv.Value); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
        }

        static readonly Dictionary<string, Mount> mounts = new Dictionary<string, Mount>(StringComparer.OrdinalIgnoreCase);
        static readonly HashSet<string> stuck = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // mount names whose unload failed
        static readonly object sync = new object();
        static bool ready;
        static volatile List<string> failed = new List<string>();   // (a new list each time: the window reads it while files are copied)

        /// <summary>Users whose registry could not be loaded the last time all were (their file is locked or damaged).</summary>
        public static List<string> Failed { get { return failed; } }

        static volatile List<string> failedDirs = new List<string>();

        /// <summary>The path is in the profile of a user whose registry could not be read: which programs they have is not known.</summary>
        public static bool OfUnread(string path)
        {
            var dirs = failedDirs;
            if (dirs.Count == 0 || string.IsNullOrEmpty(path)) return false;
            string n = FileOps.Norm(path);
            return dirs.Any(d => n.StartsWith(d, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Mounts that could not be unloaded yet (a key of them is held open somewhere).</summary>
        public static List<string> Stuck { get { lock (sync) return stuck.ToList(); } }

        static readonly IntPtr HKEY_USERS = new IntPtr(unchecked((int)0x80000003));

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        static extern int RegLoadKey(IntPtr key, string subKey, string file);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        static extern int RegUnLoadKey(IntPtr key, string subKey);

        /// <summary>Loading and unloading a registry file needs these two privileges; they are on only while it is done.</summary>
        static IDisposable Privileged()
        {
            return Secure.Privileges("SeRestorePrivilege", "SeBackupPrivilege");
        }

        /// <summary>Another Wisp Cleaner (another administrator's session on a terminal server) may have mounts of its own.</summary>
        static bool OtherInstanceRunning()
        {
            try
            {
                using (var self = Process.GetCurrentProcess())
                    foreach (var p in Process.GetProcesses())
                        using (p)
                        {
                            if (p.Id == self.Id) continue;
                            string n = p.ProcessName;
                            if (n.StartsWith("WispCleaner", StringComparison.OrdinalIgnoreCase)) return true;
                        }
            }
            catch { }
            return false;
        }

        static void Prepare()
        {
            if (ready) return;
            ready = true;
            // Whatever an earlier run left loaded (it was killed in the middle) goes first, but for what another running
            // copy of the app has. Whose the folders are cannot be seen: they wait until this copy is the only one.
            foreach (string name in SignedIn())
                if (name.StartsWith(MountPrefix, StringComparison.OrdinalIgnoreCase) && !OfAnother(SidOf(name)) && !Unload(name)) stuck.Add(name);
            if (!OtherInstanceRunning())
                try
                {
                    foreach (string dir in Directory.GetDirectories(CopyHome, CopyPrefix + "*")) DropCopy(dir);
                }
                catch { }
            AppDomain.CurrentDomain.ProcessExit += (s, e) => LetGo();
            AppDomain.CurrentDomain.UnhandledException += (s, e) => LetGo();
        }

        static bool Unload(string name, int tries = 10)
        {
            using (Privileged())
                for (int i = 0; i < tries; i++)
                {
                    // Registry handles the program dropped without closing keep a hive loaded.
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    int rc = RegUnLoadKey(HKEY_USERS, name);
                    if (rc == 0 || rc == 2 /* not loaded */) return true;
                    System.Threading.Thread.Sleep(100);
                }
            return false;
        }

        /// <summary>Retries the unloads that failed before (called with the lock held).</summary>
        static void RetryStuck()
        {
            foreach (string name in stuck.ToList())
                if (!mounts.Keys.Any(sid => name.StartsWith(MountPrefix + sid, StringComparison.OrdinalIgnoreCase)) && Unload(name, 2))
                    stuck.Remove(name);
        }

        static HashSet<string> SignedIn()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try { foreach (string n in Registry.Users.GetSubKeyNames()) set.Add(n); }
            catch { }
            return set;
        }

        /// <summary>The user is signed in now: their registry is under HKEY_USERS\SID.</summary>
        public static bool IsSignedIn(string sid)
        {
            return sid != null && SignedIn().Contains(sid);
        }

        /// <summary>This app has the user's registry loaded under HKEY_USERS\WispUser_SID at the moment.</summary>
        public static bool IsMounted(string sid)
        {
            lock (sync) return sid != null && mounts.ContainsKey(sid);
        }

        /// <summary>
        /// What is written under HKEY_USERS\WispUser_SID (classes: under WispUser_SID_Classes) really reaches the user's own file —
        /// and what is missing there is really missing. Not so for a copy, or when only one of the two files could be loaded.
        /// </summary>
        public static bool IsWritable(string sid, bool classes)
        {
            Mount m;
            lock (sync) return sid != null && mounts.TryGetValue(sid, out m) && m.Copy == null && (!classes || m.Classes);
        }

        /// <summary>The path is in the separate file with a user's classes.</summary>
        public static bool InClasses(string subKey)
        {
            int end = subKey == null ? -1 : subKey.IndexOf('\\');
            return (end > 0 ? subKey.Substring(0, end) : subKey ?? "").EndsWith("_Classes", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The user a path under HKEY_USERS\SID is of, when they have signed out since it was found: their registry is a closed file
        /// again, and "no such key" says nothing. null while they are signed in, and for any other path.
        /// </summary>
        public static string SignedOut(RegistryHive hive, string subKey)
        {
            if (hive != RegistryHive.Users || subKey == null || !subKey.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase)) return null;
            int end = subKey.IndexOf('\\');
            string sid = end > 0 ? subKey.Substring(0, end) : subKey;
            if (sid.EndsWith("_Classes", StringComparison.OrdinalIgnoreCase)) sid = sid.Substring(0, sid.Length - 8);
            return IsSignedIn(sid) ? null : sid;
        }

        /// <summary>Profiles whose registry is closed now: not signed in, with a registry file on the disk.</summary>
        public static List<UserProfile> Closed()
        {
            if (!Secure.IsElevated) return new List<UserProfile>();
            var online = SignedIn();
            return UserProfiles.All.Where(u => u.Sid != null && !online.Contains(u.Sid) && !u.IsSelf &&
                                               File.Exists(Path.Combine(u.Dir, "NTUSER.DAT"))).ToList();
        }

        /// <summary>The users whose registry this app has loaded at the moment, as roots for the registry code.</summary>
        public static List<UserRoot> Roots()
        {
            lock (sync)
                return mounts.Values.Select(m => new UserRoot
                {
                    Hive = RegistryHive.Users, Prefix = MountPrefix + m.Sid + "\\", Sid = m.Sid, Offline = true,
                    Classes = m.Classes ? MountPrefix + m.Sid + "_Classes\\" : MountPrefix + m.Sid + @"\Software\Classes\",
                }).ToList();
        }

        /// <summary>The registry of every user who is not signed in, to read, until the result is disposed.</summary>
        public static IDisposable LoadAll()
        {
            var closed = Closed();
            var scope = Read(closed.Select(u => u.Sid));
            lock (sync)
            {
                var unread = closed.Where(u => !mounts.ContainsKey(u.Sid)).ToList();
                failedDirs = unread.Select(u => FileOps.Norm(u.Dir)).ToList();
                failed = unread.Select(u => u.Name).ToList();
            }
            return scope;
        }

        /// <summary>The registry of these users (those not signed in) to read: what is written to it is lost.</summary>
        public static IDisposable Read(IEnumerable<string> sids) { return Load(sids, true); }

        /// <summary>The registry of these users (those not signed in) to change, loaded until the result is disposed.</summary>
        public static IDisposable Load(IEnumerable<string> sids) { return Load(sids, false); }

        static IDisposable Load(IEnumerable<string> sids, bool copies)
        {
            var taken = new List<string>();
            if (!Secure.IsElevated) return new Scope(taken);
            int me = System.Threading.Thread.CurrentThread.ManagedThreadId;
            lock (sync)
            {
                Prepare();
                RetryStuck();
                int end = Environment.TickCount + (copies ? 20000 : 60000);
                foreach (string sid in sids.Where(s => s != null).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    Mount m;
                    // A copy is being read somewhere in the program: the file itself can be loaded once that is over.
                    while (!copies && mounts.TryGetValue(sid, out m) && m.Copy != null && !m.Holders.Contains(me) && unchecked(end - Environment.TickCount) > 0)
                        System.Threading.Monitor.Wait(sync, 500);
                    // Another Wisp Cleaner (of another administrator) has it: its removal must not lose the file it writes to.
                    while (!mounts.ContainsKey(sid) && OfAnother(sid) && unchecked(end - Environment.TickCount) > 0)
                        System.Threading.Monitor.Wait(sync, 500);
                    if (mounts.TryGetValue(sid, out m))
                    {
                        if (!copies && m.Copy != null) continue;   // (never write into a copy: it would only look done)
                        m.Count++;
                        m.Holders.Add(me);
                        taken.Add(sid);
                        continue;
                    }
                    m = MountNow(sid, copies);
                    if (m == null) continue;
                    m.Count = 1;
                    m.Holders.Add(me);
                    mounts[sid] = m;
                    taken.Add(sid);
                }
            }
            return new Scope(taken);
        }

        /// <summary>The user's registry is loaded, and not by this program (nor left over from a run that is no more).</summary>
        static bool OfAnother(string sid)
        {
            if (mounts.ContainsKey(sid)) return false;
            try
            {
                System.Threading.EventWaitHandle h;
                if (!System.Threading.EventWaitHandle.TryOpenExisting(SignPrefix + sid, out h)) return false;
                h.Dispose();
                return true;
            }
            catch (UnauthorizedAccessException) { return true; }
            catch (IOException) { return false; }
        }

        const string SignPrefix = @"Global\WispCleaner.Hive.";

        /// <summary>Loads one user's registry (called with the lock held); null when they are signed in or it cannot be.</summary>
        static Mount MountNow(string sid, bool copies)
        {
            var online = SignedIn();
            if (online.Contains(sid)) return null;   // signed in: their registry is under HKEY_USERS already
            var u = UserProfiles.BySid(sid);
            if (u == null) return null;
            string file = Path.Combine(u.Dir, "NTUSER.DAT"), classes = Path.Combine(u.Dir, @"AppData\Local\Microsoft\Windows\UsrClass.dat");
            if (!File.Exists(file)) return null;
            if (OfAnother(sid)) return null;
            if (online.Contains(MountPrefix + sid))
            {
                // Left loaded by a failed unload (or another copy of the app): try to let it go first.
                if (!Unload(MountPrefix + sid, 2)) return null;
                if (online.Contains(MountPrefix + sid + "_Classes")) Unload(MountPrefix + sid + "_Classes", 2);
                stuck.Remove(MountPrefix + sid);
            }
            var m = new Mount { Sid = sid };
            try
            {
                bool first;
                m.Sign = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.ManualReset, SignPrefix + sid, out first);
                if (!first) { m.Sign.Dispose(); return null; }   // (another copy of the app came first this very moment)
            }
            catch (UnauthorizedAccessException) { return null; }
            catch (IOException) { }
            string load = file, loadClasses = File.Exists(classes) ? classes : null;
            if (copies)
            {
                if (!RoomFor(file, loadClasses)) { Unsign(m); return null; }
                try { m.Copy = NewCopyFolder(); }
                catch (IOException) { Unsign(m); return null; }
                catch (UnauthorizedAccessException) { Unsign(m); return null; }
                load = CopyHive(file, m.Copy);
                if (loadClasses != null) loadClasses = CopyHive(classes, m.Copy);
            }
            else
                foreach (string f in new[] { file, loadClasses })
                    if (f != null) m.Dates[f] = File.GetLastWriteTimeUtc(f);
            using (Privileged())
            {
                if (load == null || RegLoadKey(HKEY_USERS, MountPrefix + sid, load) != 0)
                {
                    if (m.Copy != null) DropCopy(m.Copy);
                    Unsign(m);
                    return null;
                }
                if (loadClasses != null && RegLoadKey(HKEY_USERS, MountPrefix + sid + "_Classes", loadClasses) == 0) m.Classes = true;
            }
            return m;
        }

        /// <summary>Unloads what a mount had loaded and tidies up after it (called with the lock held).</summary>
        static void Dismount(Mount m, int tries)
        {
            bool gone = true;
            if (m.Classes && !Unload(MountPrefix + m.Sid + "_Classes", tries)) { stuck.Add(MountPrefix + m.Sid + "_Classes"); gone = false; }
            if (!Unload(MountPrefix + m.Sid, tries)) { stuck.Add(MountPrefix + m.Sid); gone = false; }
            if (m.Copy != null) { if (gone) DropCopy(m.Copy); }   // (else the next start does)
            else GiveDatesBack(m);
            Unsign(m);
        }

        static void Unsign(Mount m)
        {
            if (m.Sign != null) m.Sign.Dispose();
            m.Sign = null;
        }

        /// <summary>The users whose loaded registry these registry paths (HKU\WispUser_&lt;SID&gt;\…) are in.</summary>
        public static IEnumerable<string> SidsIn(IEnumerable<string> subKeys)
        {
            foreach (string s in subKeys)
            {
                string sid = SidOf(s);
                if (sid != null) yield return sid;
            }
        }

        /// <summary>The SID of a HKU\WispUser_&lt;SID&gt;[_Classes]\… path; null for any other path.</summary>
        public static string SidOf(string subKey)
        {
            if (subKey == null || !subKey.StartsWith(MountPrefix, StringComparison.OrdinalIgnoreCase)) return null;
            int end = subKey.IndexOf('\\');
            string sid = (end > 0 ? subKey.Substring(0, end) : subKey).Substring(MountPrefix.Length);
            if (sid.EndsWith("_Classes", StringComparison.OrdinalIgnoreCase)) sid = sid.Substring(0, sid.Length - 8);
            return sid;
        }

        /// <summary>
        /// The same key where the user's registry is now: WispUser_SID\… becomes SID\… once they have signed in.
        /// </summary>
        public static string Online(string subKey)
        {
            string sid = SidOf(subKey);
            return sid == null ? subKey : subKey.Substring(MountPrefix.Length);
        }

        static void Release(IEnumerable<string> sids, int thread)
        {
            lock (sync)
                foreach (string sid in sids)
                {
                    Mount m;
                    if (!mounts.TryGetValue(sid, out m)) continue;
                    m.Holders.Remove(thread);
                    if (--m.Count > 0) continue;
                    mounts.Remove(sid);
                    Dismount(m, 10);
                    System.Threading.Monitor.PulseAll(sync);
                }
        }

        /// <summary>
        /// Unloads everything at once: the program ends, or it has failed and a message about that may wait for hours. (A user whose
        /// file is still loaded gets a temporary profile when they sign in.)
        /// </summary>
        internal static void LetGo()
        {
            bool mine = false;
            try
            {
                System.Threading.Monitor.TryEnter(sync, 3000, ref mine);
                if (!mine) return;
                foreach (var m in mounts.Values.ToList()) Dismount(m, 2);
                mounts.Clear();
                foreach (string name in stuck.ToList()) Unload(name, 1);
                stuck.Clear();
            }
            catch { }
            finally { if (mine) System.Threading.Monitor.Exit(sync); }
        }

        class Scope : IDisposable
        {
            List<string> sids;
            readonly int thread = System.Threading.Thread.CurrentThread.ManagedThreadId;
            public Scope(List<string> sids) { this.sids = sids; }
            public void Dispose()
            {
                var s = sids;
                sids = null;
                if (s != null && s.Count > 0) Release(s, thread);
            }
        }
    }
}
