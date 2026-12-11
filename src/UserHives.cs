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
    /// </summary>
    static class UserHives
    {
        public const string MountPrefix = "WispUser_";

        class Mount
        {
            public string Sid;
            public int Count;
            public bool Classes;
        }

        static readonly Dictionary<string, Mount> mounts = new Dictionary<string, Mount>(StringComparer.OrdinalIgnoreCase);
        static readonly HashSet<string> stuck = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // mount names whose unload failed
        static readonly object sync = new object();
        static bool ready;
        static readonly List<string> failed = new List<string>();

        /// <summary>Users whose registry could not be loaded the last time all were (their file is locked or damaged).</summary>
        public static List<string> Failed { get { lock (sync) return failed.ToList(); } }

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
            // Whatever an earlier run left loaded (it was killed in the middle) goes first — unless another copy
            // of the app is running, whose live mounts these may be.
            if (!OtherInstanceRunning())
                try
                {
                    foreach (string name in Registry.Users.GetSubKeyNames())
                        if (name.StartsWith(MountPrefix, StringComparison.OrdinalIgnoreCase) && !Unload(name)) stuck.Add(name);
                }
                catch { }
            AppDomain.CurrentDomain.ProcessExit += (s, e) => ReleaseAll(2);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => ReleaseAll(2);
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

        /// <summary>The registry of every user who is not signed in, loaded until the result is disposed.</summary>
        public static IDisposable LoadAll()
        {
            var closed = Closed();
            var scope = Load(closed.Select(u => u.Sid));
            lock (sync)
            {
                failed.Clear();
                failed.AddRange(closed.Where(u => !mounts.ContainsKey(u.Sid)).Select(u => u.Name));
            }
            return scope;
        }

        /// <summary>The registry of these users (those not signed in), loaded until the result is disposed.</summary>
        public static IDisposable Load(IEnumerable<string> sids)
        {
            var taken = new List<string>();
            if (!Secure.IsElevated) return new Scope(taken);
            lock (sync)
            {
                Prepare();
                RetryStuck();
                var online = SignedIn();
                using (Privileged())
                    foreach (string sid in sids.Where(s => s != null).Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        Mount m;
                        if (mounts.TryGetValue(sid, out m)) { m.Count++; taken.Add(sid); continue; }
                        if (online.Contains(sid)) continue;   // signed in: their registry is under HKEY_USERS already
                        var u = UserProfiles.BySid(sid);
                        if (u == null) continue;
                        string file = Path.Combine(u.Dir, "NTUSER.DAT");
                        if (!File.Exists(file)) continue;
                        if (online.Contains(MountPrefix + sid))
                        {
                            // Left loaded by a failed unload (or another copy of the app): try to let it go first.
                            if (!Unload(MountPrefix + sid, 2)) continue;
                            if (online.Contains(MountPrefix + sid + "_Classes")) Unload(MountPrefix + sid + "_Classes", 2);
                            stuck.Remove(MountPrefix + sid);
                        }
                        if (RegLoadKey(HKEY_USERS, MountPrefix + sid, file) != 0) continue;
                        m = new Mount { Sid = sid, Count = 1 };
                        string classes = Path.Combine(u.Local, @"Microsoft\Windows\UsrClass.dat");
                        if (File.Exists(classes) && RegLoadKey(HKEY_USERS, MountPrefix + sid + "_Classes", classes) == 0) m.Classes = true;
                        mounts[sid] = m;
                        taken.Add(sid);
                    }
            }
            return new Scope(taken);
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

        static void Release(IEnumerable<string> sids)
        {
            lock (sync)
                foreach (string sid in sids)
                {
                    Mount m;
                    if (!mounts.TryGetValue(sid, out m) || --m.Count > 0) continue;
                    mounts.Remove(sid);
                    if (m.Classes && !Unload(MountPrefix + sid + "_Classes")) stuck.Add(MountPrefix + sid + "_Classes");
                    if (!Unload(MountPrefix + sid)) stuck.Add(MountPrefix + sid);
                }
        }

        static void ReleaseAll(int tries)
        {
            try
            {
                lock (sync)
                {
                    foreach (var m in mounts.Values.ToList())
                    {
                        if (m.Classes) Unload(MountPrefix + m.Sid + "_Classes", tries);
                        Unload(MountPrefix + m.Sid, tries);
                    }
                    mounts.Clear();
                    foreach (string name in stuck.ToList()) Unload(name, 1);
                    stuck.Clear();
                }
            }
            catch { }
        }

        class Scope : IDisposable
        {
            List<string> sids;
            public Scope(List<string> sids) { this.sids = sids; }
            public void Dispose()
            {
                var s = sids;
                sids = null;
                if (s != null && s.Count > 0) Release(s);
            }
        }
    }
}
