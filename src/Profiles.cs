using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace Wisp
{
    /// <summary>One Windows user profile on this PC.</summary>
    class UserProfile
    {
        public string Sid, Dir, Name;
        /// <summary>
        /// The person's AppData\Local and AppData\Roaming, always on a disk of this PC. In a domain Roaming (and more) may
        /// be redirected to a server: then this is the folder in the profile, and what is on the server is left alone.
        /// </summary>
        public string Local, Roaming;
        /// <summary>Their %TEMP% where it is not AppData\Local\Temp; null otherwise.</summary>
        public string OtherTemp;
        /// <summary>Where their Documents, Desktop, Downloads and the like really are, when they are signed in: never cleaned, never deleted as a whole.</summary>
        public readonly List<string> Own = new List<string>();
        /// <summary>Where their settings say APPDATA, LOCALAPPDATA and TEMP are, wherever that is ("": cannot be told).</summary>
        public readonly Dictionary<string, string> Real = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public bool IsSelf;   // the account this app runs as
        public bool IsShell;  // the signed-in user whose desktop is shown
    }

    /// <summary>
    /// The profiles whose files are cleaned. As administrator — often another account typed in at the
    /// UAC prompt — the app's own %LOCALAPPDATA% is not the signed-in user's, so every real profile
    /// from ProfileList is covered. Without administrator rights other profiles cannot be read: only one's own.
    /// </summary>
    static class UserProfiles
    {
        static List<UserProfile> cache;
        static readonly object sync = new object();

        /// <summary>The signed-in user first, then this app's account, then the rest by name.</summary>
        public static List<UserProfile> All
        {
            get
            {
                lock (sync)
                {
                    if (cache == null) cache = Load();
                    return cache;
                }
            }
        }

        public static bool Many { get { return All.Count > 1; } }

        public static UserProfile BySid(string sid)
        {
            return sid == null ? null : All.FirstOrDefault(p => string.Equals(p.Sid, sid, StringComparison.OrdinalIgnoreCase));
        }

        static List<UserProfile> Load()
        {
            var list = new List<UserProfile>();
            string self = Secure.SelfSid, shell = Secure.ShellSid;
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            list.Add(new UserProfile
            {
                Sid = self, Dir = home, Name = Path.GetFileName(home.TrimEnd('\\')), IsSelf = true,
                IsShell = shell == null || string.Equals(shell, self, StringComparison.OrdinalIgnoreCase),
                Local = Path.Combine(home, @"AppData\Local"), Roaming = Path.Combine(home, @"AppData\Roaming"),
            });
            var me = list[0];
            me.Local = Theirs(me, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)) ?? me.Local;
            me.Roaming = Theirs(me, Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)) ?? me.Roaming;
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(ShellFolders)) OwnFolders(me, k);
            }
            catch (System.Security.SecurityException) { }
            me.OtherTemp = TempOf(me, Path.GetTempPath());
            if (!Secure.IsElevated) return list;
            try
            {
                using (var b = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var k = b.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList"))
                {
                    if (k == null) return list;
                    foreach (string sid in k.GetSubKeyNames())
                    {
                        // Real accounts only (local/domain and Azure AD); not SYSTEM or service profiles.
                        if (!sid.StartsWith("S-1-5-21-") && !sid.StartsWith("S-1-12-1-")) continue;
                        if (sid.EndsWith(".bak", StringComparison.OrdinalIgnoreCase) || string.Equals(sid, self, StringComparison.OrdinalIgnoreCase)) continue;
                        string dir;
                        using (var pk = k.OpenSubKey(sid))
                            dir = pk != null ? Environment.ExpandEnvironmentVariables((pk.GetValue("ProfileImagePath") as string) ?? "") : "";
                        if (dir.Length < 4 || !Drives.IsLocal(dir) || !Directory.Exists(dir) || list.Any(p => string.Equals(p.Dir.TrimEnd('\\'), dir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))) continue;
                        var u = new UserProfile
                        {
                            Sid = sid, Dir = dir, Name = Path.GetFileName(dir.TrimEnd('\\')),
                            IsShell = string.Equals(sid, shell, StringComparison.OrdinalIgnoreCase),
                            Local = Path.Combine(dir, @"AppData\Local"), Roaming = Path.Combine(dir, @"AppData\Roaming"),
                        };
                        AsSetUp(u);
                        list.Add(u);
                    }
                }
            }
            catch { }
            return list.OrderBy(p => p.IsShell ? 0 : p.IsSelf ? 1 : 2).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        /// <summary>
        /// A folder a user's own settings name as theirs (AppData, TEMP) — when it is. Anyone can write any path there, and what
        /// is in it is deleted with administrator rights: so it lies in their profile or belongs to them, on a disk of this PC,
        /// and never among the files of Windows, of programs or of another user. null: the usual place is taken.
        /// </summary>
        static string Theirs(UserProfile u, string dir)
        {
            try
            {
                if (string.IsNullOrEmpty(dir) || !Drives.IsLocal(dir)) return null;
                dir = Path.GetFullPath(dir).TrimEnd('\\');
                if (dir.Length < 4 || !Directory.Exists(dir) || Within(u.Dir, dir)) return null;
                if (Within(dir, u.Dir)) return dir;
                foreach (var f in new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData })
                {
                    string no = Environment.GetFolderPath(f);
                    if (no.Length > 0 && Within(dir, no)) return null;
                }
                string users = Path.GetDirectoryName(u.Dir.TrimEnd('\\'));
                if (users != null && users.Length > 3 && Within(dir, users)) return null;
                if (!Secure.IsElevated) return dir;   // (with their own rights only their own files can go)
                return !Secure.HasReparsePoint(dir) && Secure.OwnedBy(dir, u.Sid) ? dir : null;
            }
            catch (ArgumentException) { return null; }
            catch (NotSupportedException) { return null; }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (System.Security.SecurityException) { return null; }
        }

        const string ShellFolders = @"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders";

        static void OwnFolders(UserProfile u, RegistryKey k)
        {
            if (k == null) return;
            foreach (string name in k.GetValueNames())
            {
                string dir = Place(u, k.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string);
                if (!string.IsNullOrEmpty(dir)) u.Own.Add(dir);
            }
        }

        /// <summary>
        /// Where another signed-in user really has AppData and TEMP (an administrator may have moved them): asked of their
        /// registry. Of users who are away the usual places are taken; their registry is not opened for this.
        /// </summary>
        static void AsSetUp(UserProfile u)
        {
            try
            {
                using (var k = Registry.Users.OpenSubKey(u.Sid + "\\" + ShellFolders))
                    if (k != null)
                    {
                        OwnFolders(u, k);
                        u.Local = Theirs(u, Place(u, k.GetValue("Local AppData", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string)) ?? u.Local;
                        u.Roaming = Theirs(u, Place(u, k.GetValue("AppData", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string)) ?? u.Roaming;
                    }
                using (var k = Registry.Users.OpenSubKey(u.Sid + @"\Environment"))
                    if (k != null)
                        u.OtherTemp = TempOf(u, Place(u, k.GetValue("TEMP", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string));
            }
            catch (System.Security.SecurityException) { }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
            catch (ArgumentException) { }   // (one user's odd value must not cost the others their place in the list)
            catch (NotSupportedException) { }
        }

        /// <summary>
        /// Where a folder of theirs really is, to read their registry with ("%LOCALAPPDATA%\App\app.exe"): also on a server, or in a
        /// folder that would not be cleaned (u.Local is only where cleaning may go). "" when it cannot be told, for one: of a
        /// user who is away and whose registry is not open now.
        /// </summary>
        static string RealPlace(UserProfile u, string what)
        {
            lock (u.Real) { string known; if (u.Real.TryGetValue(what, out known)) return known; }
            bool temp = what == "TEMP";
            string name = temp ? "TEMP" : what == "APPDATA" ? "AppData" : "Local AppData", usual = temp ? @"%USERPROFILE%\AppData\Local\Temp" : what == "APPDATA" ? @"%USERPROFILE%\AppData\Roaming" : @"%USERPROFILE%\AppData\Local";
            foreach (string at in new[] { u.Sid, UserHives.MountPrefix + u.Sid })
                try
                {
                    using (var k = Registry.Users.OpenSubKey(at + "\\" + (temp ? "Environment" : ShellFolders)))
                    {
                        if (k == null) continue;
                        string text = k.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? usual;
                        if (temp)
                            foreach (string v in new[] { "LOCALAPPDATA", "APPDATA" })
                            {
                                int i = text.IndexOf("%" + v + "%", StringComparison.OrdinalIgnoreCase);
                                if (i < 0) continue;
                                string real = RealPlace(u, v);
                                if (real.Length == 0) return "";
                                text = text.Substring(0, i) + real + text.Substring(i + v.Length + 2);
                            }
                        text = (Place(u, text) ?? "").TrimEnd('\\');
                        lock (u.Real) u.Real[what] = text;
                        return text;
                    }
                }
                catch (System.Security.SecurityException) { }
                catch (UnauthorizedAccessException) { }
                catch (IOException) { }
            return "";
        }

        /// <summary>A path of a user's registry; null when a variable in it is not known.</summary>
        static string Place(UserProfile u, string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            foreach (var kv in new[] { new[] { "%USERPROFILE%", u.Dir }, new[] { "%LOCALAPPDATA%", u.Local }, new[] { "%APPDATA%", u.Roaming }, new[] { "%USERNAME%", u.Name } })
            {
                int i = text.IndexOf(kv[0], StringComparison.OrdinalIgnoreCase);
                if (i >= 0) text = text.Substring(0, i) + kv[1] + text.Substring(i + kv[0].Length);
            }
            foreach (string v in userVars) if (text.IndexOf("%" + v + "%", StringComparison.OrdinalIgnoreCase) >= 0) return null;
            text = Environment.ExpandEnvironmentVariables(text);
            return text.IndexOf('%') < 0 ? text : null;
        }

        /// <summary>
        /// A folder a user's TEMP is set to, when it may be cleaned: theirs, not one of their own folders, and with a name that
        /// says it is for temporary files ("Temp", "my_tmp"; not "Templates"). (TEMP set to D:\ or to D:\Work would hand
        /// somebody's files to the cleaning.) null also when it is the usual one.
        /// </summary>
        static string TempOf(UserProfile u, string dir)
        {
            dir = Theirs(u, dir);
            if (dir == null || Within(dir, Path.Combine(u.Local, "Temp"))) return null;
            string appData = Path.Combine(u.Dir, "AppData");
            foreach (string own in u.Own) if (Drives.IsLocal(own) && !Within(own, appData) && Within(dir, own)) return null;
            string name = Path.GetFileName(dir);
            int n;
            // (A terminal server gives every session a numbered folder of its own in it.)
            if (int.TryParse(name, out n)) name = Path.GetFileName(Path.GetDirectoryName(dir) ?? "");
            return System.Text.RegularExpressions.Regex.IsMatch(name, "(^|[^a-z])(temp|tmp|temporary)([^a-z]|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase) ? dir : null;
        }

        // (FileOps itself asks for the profiles while it starts.)
        static bool Within(string path, string root)
        {
            return (path.TrimEnd('\\') + "\\").StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
        }

        static readonly string[] userVars = { "USERPROFILE", "APPDATA", "LOCALAPPDATA", "TEMP", "TMP", "HOMEPATH", "USERNAME", "ONEDRIVE" };

        /// <summary>
        /// Expands %VARS% of a value from the registry of the user with this SID (null: the machine's own
        /// values): %LOCALAPPDATA% of Alice's registry is in Alice's profile, not in this app's. A per-user
        /// variable of a user whose profile is unknown stays unexpanded (callers treat "%" as "cannot tell").
        /// </summary>
        public static string Expand(string text, string sid)
        {
            if (string.IsNullOrEmpty(text) || text.IndexOf('%') < 0) return text ?? "";
            // A machine value with a per-user variable: whose profile is meant cannot be told — this app's account
            // (another administrator, or administrator protection's own account) is surely not the answer.
            if (sid == null)
                foreach (string v in userVars)
                    if (text.IndexOf("%" + v + "%", StringComparison.OrdinalIgnoreCase) >= 0) return text;
            if (sid != null && !string.Equals(sid, Secure.SelfSid, StringComparison.OrdinalIgnoreCase))
            {
                var u = BySid(sid);
                foreach (string v in userVars)
                {
                    int i = text.IndexOf("%" + v + "%", StringComparison.OrdinalIgnoreCase);
                    if (i < 0) continue;
                    if (u == null) return text;
                    string value;
                    switch (v)
                    {
                        case "USERPROFILE": value = u.Dir; break;
                        case "APPDATA": case "LOCALAPPDATA": value = RealPlace(u, v); break;
                        case "TEMP": case "TMP": value = RealPlace(u, "TEMP"); break;
                        case "HOMEPATH": value = u.Dir.Length > 2 && u.Dir[1] == ':' ? u.Dir.Substring(2) : u.Dir; break;
                        case "USERNAME": value = u.Name; break;
                        default: return text;   // OneDrive: wherever that user keeps it — cannot tell
                    }
                    if (value.Length == 0) return text;
                    while (i >= 0)
                    {
                        text = text.Substring(0, i) + value + text.Substring(i + v.Length + 2);
                        i = text.IndexOf("%" + v + "%", i + value.Length, StringComparison.OrdinalIgnoreCase);
                    }
                }
            }
            return Environment.ExpandEnvironmentVariables(text);
        }

        /// <summary>The same folder under %LOCALAPPDATA% of every profile.</summary>
        public static Func<IEnumerable<string>> Local(params string[] rel)
        {
            return () => All.SelectMany(p => rel.Select(r => Path.Combine(p.Local, r)));
        }

        /// <summary>The same folder under AppData\LocalLow of every profile.</summary>
        public static Func<IEnumerable<string>> LocalLow(params string[] rel)
        {
            return () => All.SelectMany(p => rel.Select(r => Path.Combine(p.Dir, @"AppData\LocalLow", r)));
        }

        /// <summary>The same folder under %APPDATA% of every profile.</summary>
        public static Func<IEnumerable<string>> Roaming(params string[] rel)
        {
            return () => All.SelectMany(p => rel.Select(r => Path.Combine(p.Roaming, r)));
        }

        /// <summary>
        /// The accounts of Windows' own services (LocalService, NetworkService, managed service accounts) and the system's:
        /// they have a Temp and crash dumps too, and nobody ever looks there.
        /// </summary>
        public static IEnumerable<string> ServiceLocals()
        {
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var list = new List<string> { Path.Combine(win, @"System32\config\systemprofile\AppData\Local"), Path.Combine(win, @"SysWOW64\config\systemprofile\AppData\Local") };
            if (!Secure.IsElevated) return new string[0];
            try { foreach (string d in Directory.GetDirectories(Path.Combine(win, "ServiceProfiles"))) list.Add(Path.Combine(d, @"AppData\Local")); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return list;
        }

        /// <summary>The same folder under the home folder of every profile.</summary>
        public static Func<IEnumerable<string>> Home(params string[] rel)
        {
            return () => All.SelectMany(p => rel.Select(r => Path.Combine(p.Dir, r)));
        }
    }
}
