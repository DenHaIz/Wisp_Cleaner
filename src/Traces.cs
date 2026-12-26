using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Wisp
{
    /// <summary>
    /// What else in Windows names a program's folder: firewall rules, file types and links it opened, its part of other
    /// programs' menus, PATH, compatibility settings, event sources, its helpers for browsers. After an ordinary removal
    /// these stay behind most often, and point at nothing.
    /// </summary>
    static partial class ForceUninstall
    {
        /// <summary>
        /// What is left after the program's own uninstaller: folders and settings by name (Leftovers) and everything that still
        /// starts something in its folder — a service, a task, a shortcut — whether the folder is still there or not.
        /// </summary>
        public static List<Leftover> After(InstalledApp app, Keep keep)
        {
            var found = Leftovers.Find(app, keep);
            if (app.Kind != AppKind.Win32) { Doubt(app, found); return found; }
            var seen = new HashSet<string>(found.Select(Id), StringComparer.OrdinalIgnoreCase);
            Action<Leftover> add = l =>
            {
                if (!seen.Add(Id(l))) return;
                if (string.IsNullOrEmpty(l.App)) l.App = app.Name;
                found.Add(l);
            };
            var dirs = new List<string>();
            foreach (var d in InstallDirs(app, keep, true)) if (d.Item2) dirs.Add(FileOps.Norm(d.Item1));
            foreach (var l in found.Where(f => f.Kind == LeftoverKind.Folder))
            {
                l.Final = Secure.FinalPath(l.Path);
                if (l.Checked && !dirs.Any(d => FileOps.IsUnder(l.Path, d))) dirs.Add(FileOps.Norm(l.Path));
            }
            // A folder that still holds programs may be shared with a product that stays (one publisher's agent and server): what
            // starts something there is shown, not ticked — and then neither is the folder.
            var live = dirs.Where(HasPrograms).ToList();
            var empty = dirs.Except(live).ToList();
            if (empty.Count > 0) References(empty, found, add);
            if (live.Count > 0)
            {
                int before = found.Count;
                References(live, found, add);
                bool runs = false;
                foreach (var l in found.Skip(before)) { l.Checked = false; runs |= Starts(l); }
                if (runs) foreach (var l in found.Where(f => f.Kind == LeftoverKind.Folder && live.Any(d => FileOps.IsUnder(f.Path, d) || FileOps.IsUnder(d, f.Path)))) l.Checked = false;
            }
            Doubt(app, found);
            return found;
        }

        /// <summary>It starts a program (a service, a task, autostart, a shortcut), and not only remembers one.</summary>
        static bool Starts(Leftover l)
        {
            return l.Kind == LeftoverKind.Service || l.Kind == LeftoverKind.Task || l.Kind == LeftoverKind.File ||
                   l.Kind == LeftoverKind.RegValue && (l.SubKey.EndsWith(@"\Run", StringComparison.OrdinalIgnoreCase) || l.SubKey.EndsWith(@"\RunOnce", StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Programs are in the folder — or it cannot be told, because not all of it can be read.</summary>
        static bool HasPrograms(string dir)
        {
            if (Secure.Gone(dir)) return false;
            var stack = new Stack<string>();
            stack.Push(dir);
            try
            {
                while (stack.Count > 0)
                    foreach (var e in new DirectoryInfo(stack.Pop()).EnumerateFileSystemInfos())
                    {
                        if ((e.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        if ((e.Attributes & FileAttributes.Directory) != 0) stack.Push(e.FullName);
                        else if (new[] { ".exe", ".dll", ".sys", ".ocx" }.Contains(e.Extension, StringComparer.OrdinalIgnoreCase)) return true;
                    }
                return false;
            }
            catch (IOException) { return true; }
            catch (UnauthorizedAccessException) { return true; }
        }

        static string Id(Leftover l) { return l.Kind + "|" + (l.Kind == LeftoverKind.Folder ? FileOps.Norm(l.Path) : l.Path) + "|" + l.ValueName; }

        /// <summary>Everything that refers to these folders.</summary>
        static void References(List<string> dirs, List<Leftover> found, Action<Leftover> add)
        {
            Services(dirs, add);
            Tasks(dirs, add);
            Autostart(dirs, add);
            AppPaths(dirs, add);
            Com(dirs, add);
            Shortcuts(dirs, add);
            Try(() => Firewall(dirs, add));
            Try(() => NamedByPath(dirs, add));
            Try(() => Classes(dirs, found, add));
            Try(() => ByValue(dirs, add));
            Try(() => Registered(dirs, found, add));
            Try(() => Variables(dirs, add));
        }

        static void Try(Action a)
        {
            try { a(); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (System.Security.SecurityException) { }
        }

        static void Each(RegistryKey k, Action<string, RegistryKey> each)
        {
            foreach (string name in k.GetSubKeyNames())
                Try(() => { using (var sub = k.OpenSubKey(name)) if (sub != null) each(name, sub); });
        }

        static void Firewall(List<string> dirs, Action<Leftover> add)
        {
            const string rules = @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules";
            using (var k = Reg.Open(RegistryHive.LocalMachine, RegistryView.Registry64, rules))
            {
                if (k == null) return;
                foreach (string name in k.GetValueNames())
                {
                    string rule = Reg.Str(k, name);
                    var app = Regex.Match(rule, @"\|App=([^|]+)\|", RegexOptions.IgnoreCase);
                    if (!app.Success || !PathCheck.Mentions(app.Groups[1].Value, dirs)) continue;
                    var called = Regex.Match(rule, @"\|Name=([^|@][^|]*)\|", RegexOptions.IgnoreCase);
                    add(Value(RegistryHive.LocalMachine, RegistryView.Registry64, rules, name,
                        Leftover.R("Правило брандмауэра", "Firewall rule") + (called.Success ? ": " + called.Groups[1].Value : ""), true));
                }
            }
        }

        /// <summary>Keys whose values are called by the path of a program.</summary>
        static void NamedByPath(List<string> dirs, Action<Leftover> add)
        {
            const string nt = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\";
            Action<RegSource, string> look = (src, reason) => Try(() =>
            {
                using (var k = Reg.Open(src.Hive, src.View, src.Sub))
                    if (k != null)
                        foreach (string name in k.GetValueNames())
                            if (name.Length > 3 && PathCheck.Mentions(name, dirs, src.Sid)) add(Value(src.Hive, src.View, src.Sub, name, reason, true));
            });
            string compat = Leftover.R("Режим совместимости", "Compatibility setting");
            foreach (var s in RegSource.MachineAndUsers(nt + "Layers")) look(s, compat);
            foreach (var s in RegSource.MachineAndUsers(nt + @"Compatibility Assistant\Store")) look(s, compat);
            foreach (var u in Reg.UserRoots())
                look(new RegSource(u.Hive, RegistryView.Registry64, u.ClassesPrefix + @"Local Settings\Software\Microsoft\Windows\Shell\MuiCache", u.Sid), Leftover.R("Запомненное название", "Remembered name"));
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                look(new RegSource(RegistryHive.LocalMachine, view, @"SOFTWARE\Microsoft\Windows\CurrentVersion\SharedDLLs", null), Leftover.R("Счётчик общих файлов", "Shared file count"));
                look(new RegSource(RegistryHive.LocalMachine, view, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Installer\Folders", null), Leftover.R("Папка установщика Windows", "Windows Installer folder"));
            }
        }

        /// <summary>Keys that belong to the program when one value of theirs names its folder.</summary>
        static void ByValue(List<string> dirs, Action<Leftover> add)
        {
            Action<RegSource, string, string> look = (src, value, reason) => Try(() =>
            {
                using (var root = Reg.Open(src.Hive, src.View, src.Sub))
                    if (root != null)
                        Each(root, (name, k) =>
                        {
                            if (PathCheck.Mentions(Reg.Str(k, value), dirs, src.Sid)) AddKeyIfExists(src.Hive, src.View, src.Sub + "\\" + name, reason, true, add);
                        });
            });
            const string logs = @"SYSTEM\CurrentControlSet\Services\EventLog";
            using (var k = Reg.Open(RegistryHive.LocalMachine, RegistryView.Registry64, logs))
                if (k != null)
                    foreach (string log in k.GetSubKeyNames())
                        look(new RegSource(RegistryHive.LocalMachine, RegistryView.Registry64, logs + "\\" + log, null), "EventMessageFile", Leftover.R("Источник журнала событий", "Event log source"));
            foreach (string browser in new[] { @"Google\Chrome", @"Microsoft\Edge", "Mozilla", "Chromium", @"Yandex\YandexBrowser" })
                foreach (var s in RegSource.MachineAndUsers(@"SOFTWARE\" + browser + @"\NativeMessagingHosts")) look(s, "", Leftover.R("Помощник для браузера", "Browser helper"));
            foreach (var s in RegSource.MachineAndUsers(@"SOFTWARE\Microsoft\Active Setup\Installed Components")) look(s, "StubPath", Leftover.R("Настройка при входе (Active Setup)", "Set-up at sign-in (Active Setup)"));
            // A debugger set for some program: with the debugger gone that program does not start at all. Only the value goes.
            const string ifeo = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                using (var root = Reg.Open(RegistryHive.LocalMachine, view, ifeo))
                    if (root != null)
                        Each(root, (name, k) =>
                        {
                            if (PathCheck.Mentions(Reg.Str(k, "Debugger"), dirs)) add(Value(RegistryHive.LocalMachine, view, ifeo + "\\" + name, "Debugger", Leftover.R("Подмена запуска ", "Launch redirected: ") + name, true));
                        });
        }

        // ---------- file types, links, menus ----------

        /// <summary>Types and links of Windows itself: a program may have put itself there, the key is not its own.</summary>
        static readonly HashSet<string> windowsTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "http", "https", "ftp", "mailto", "file", "txtfile", "htmlfile", "mhtmlfile", "xmlfile", "xhtmlfile", "svgfile", "jpegfile", "pngfile", "giffile", "tiffile", "Paint.Picture",
            "exefile", "comfile", "batfile", "cmdfile", "regfile", "inffile", "inifile", "lnkfile", "piffile", "scrfile", "dllfile", "sysfile", "cplfile", "mscfile", "hlpfile", "chm.file",
            "rtffile", "CABFolder", "CompressedFolder", "Microsoft.PowerShellScript.1", "VBSFile", "JSFile", "WSFFile", "Msi.Package", "Msi.Patch", "InternetShortcut", "ms-settings", "tel", "callto", "webcal", "feed",
        };
        /// <summary>Not types: whatever programs add to the menus of all files, folders and drives.</summary>
        static readonly string[] places = { "*", "AllFilesystemObjects", "Directory", @"Directory\Background", "Folder", "Drive", "DesktopBackground", "lnkfile" };
        static readonly HashSet<string> notTypes = new HashSet<string>(places.Concat(new[] { "CLSID", "Interface", "TypeLib", "AppID", "Installer", "Wow6432Node", "Local Settings", "ActivatableClasses", "MIME", "Media Type", "Record", "Component Categories", "Extensions", "PackagedCom", "SystemFileAssociations", "Applications" }), StringComparer.OrdinalIgnoreCase);

        static void Classes(List<string> dirs, List<Leftover> found, Action<Leftover> add)
        {
            var roots = new List<RegSource> { new RegSource(RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Classes\", null) };
            foreach (var u in Reg.UserRoots()) roots.Add(new RegSource(u.Hive, RegistryView.Registry64, u.ClassesPrefix, u.Sid));
            string type = Leftover.R("Тип файлов или ссылок", "File or link type"), menu = Leftover.R("Пункт в меню проводника", "Explorer menu item");
            // The COM classes of the program that were found already.
            var clsids = new HashSet<string>(found.Where(f => f.Kind == LeftoverKind.RegKey && f.Checked).Select(f => Regex.Match(f.SubKey, @"\\CLSID\\(\{[^\\]+\})$", RegexOptions.IgnoreCase))
                .Where(m => m.Success).Select(m => m.Groups[1].Value), StringComparer.OrdinalIgnoreCase);
            foreach (var src in roots)
            {
                var gone = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var root = Reg.Open(src.Hive, src.View, src.Sub.TrimEnd('\\')))
                {
                    if (root == null) continue;
                    var names = root.GetSubKeyNames();
                    foreach (string n in names)
                    {
                        if (n.StartsWith(".") || notTypes.Contains(n)) continue;
                        string name = n;
                        Try(() =>
                        {
                            bool whole;
                            var verbs = Verbs(root, name, dirs, src.Sid, out whole);
                            if (verbs.Count == 0) return;
                            bool windows = windowsTypes.Contains(name);
                            if (whole && !windows)
                            {
                                gone.Add(name);
                                AddKeyIfExists(src.Hive, src.View, src.Sub + name, type, true, add);
                            }
                            // (In a type of Windows itself: shown, for the person to decide.)
                            else foreach (string v in verbs) AddKeyIfExists(src.Hive, src.View, src.Sub + name + @"\shell\" + v, menu, !windows, add);
                        });
                    }
                    Try(() =>
                    {
                        using (var apps = root.OpenSubKey("Applications"))
                            if (apps != null)
                                foreach (string exe in apps.GetSubKeyNames())
                                {
                                    bool whole;
                                    if (Verbs(apps, exe, dirs, src.Sid, out whole).Count > 0 && whole) AddKeyIfExists(src.Hive, src.View, src.Sub + @"Applications\" + exe, Leftover.R("«Открыть с помощью»", "\"Open with\""), true, add);
                                }
                    });
                    var at = places.ToList();
                    Try(() => { using (var k = root.OpenSubKey("SystemFileAssociations")) if (k != null) at.AddRange(k.GetSubKeyNames().Select(x => @"SystemFileAssociations\" + x)); });
                    foreach (string p in at)
                    {
                        string place = p;
                        Try(() =>
                        {
                            bool whole;
                            foreach (string v in Verbs(root, place, dirs, src.Sid, out whole)) AddKeyIfExists(src.Hive, src.View, src.Sub + place + @"\shell\" + v, menu, true, add);
                            if (clsids.Count == 0) return;
                            foreach (string kind in new[] { "ContextMenuHandlers", "PropertySheetHandlers", "DragDropHandlers", "CopyHookHandlers" })
                                using (var k = root.OpenSubKey(place + @"\shellex\" + kind))
                                    if (k != null)
                                        Each(k, (name, h) =>
                                        {
                                            if (clsids.Contains(name) || clsids.Contains(Reg.Str(h, ""))) AddKeyIfExists(src.Hive, src.View, src.Sub + place + @"\shellex\" + kind + "\\" + name, menu, true, add);
                                        });
                        });
                    }
                    // Extensions that lead to a type which goes: only what they say about it.
                    if (gone.Count > 0)
                        foreach (string ext in names.Where(n => n.StartsWith(".")))
                        {
                            string e = ext;
                            Try(() =>
                            {
                                using (var k = root.OpenSubKey(e))
                                {
                                    if (k == null) return;
                                    string opens = Leftover.R("Чем открывать ", "What opens ") + e;
                                    if (gone.Contains(Reg.Str(k, ""))) add(Value(src.Hive, src.View, src.Sub + e, "", opens, true));
                                    using (var with = k.OpenSubKey("OpenWithProgids"))
                                        if (with != null)
                                            foreach (string v in with.GetValueNames()) if (gone.Contains(v)) add(Value(src.Hive, src.View, src.Sub + e + @"\OpenWithProgids", v, opens, true));
                                }
                            });
                        }
                    Try(() => TypeLibs(root, src, dirs, add));
                }
            }
            if (clsids.Count > 0)
                foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                {
                    const string icons = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\ShellIconOverlayIdentifiers";
                    using (var k = Reg.Open(RegistryHive.LocalMachine, view, icons))
                        if (k != null) Each(k, (name, h) => { if (clsids.Contains(Reg.Str(h, ""))) AddKeyIfExists(RegistryHive.LocalMachine, view, icons + "\\" + name, Leftover.R("Значки на файлах", "Icons over files"), true, add); });
                }
        }

        /// <summary>The verbs of a type ("open", "edit"…) that start something in the folders. whole: nothing in it is anyone else's.</summary>
        static List<string> Verbs(RegistryKey root, string type, List<string> dirs, string sid, out bool whole)
        {
            whole = false;
            var mine = new List<string>();
            using (var shell = root.OpenSubKey(type + @"\shell"))
            {
                if (shell == null) return mine;
                int others = 0;
                foreach (string v in shell.GetSubKeyNames())
                    using (var c = shell.OpenSubKey(v + @"\command"))
                    {
                        if (c == null) continue;
                        if (PathCheck.Mentions(Reg.Str(c, ""), dirs, sid)) mine.Add(v); else others++;
                    }
                if (mine.Count == 0 || others > 0) return mine;
            }
            using (var icon = root.OpenSubKey(type + @"\DefaultIcon"))
            {
                string of = icon != null ? Reg.Str(icon, "") : "";
                whole = of.Length == 0 || of == "%1" || PathCheck.Mentions(of, dirs, sid);
            }
            return mine;
        }

        static void TypeLibs(RegistryKey root, RegSource src, List<string> dirs, Action<Leftover> add)
        {
            using (var libs = root.OpenSubKey("TypeLib"))
                if (libs != null)
                    Each(libs, (id, lib) =>
                    {
                        var versions = lib.GetSubKeyNames();
                        int mine = 0;
                        foreach (string v in versions)
                            using (var ver = lib.OpenSubKey(v))
                            {
                                bool here = false;
                                if (ver != null)
                                    foreach (string lang in ver.GetSubKeyNames())
                                        foreach (string bits in new[] { "win32", "win64" })
                                            using (var p = ver.OpenSubKey(lang + "\\" + bits)) if (p != null && PathCheck.Mentions(Reg.Str(p, ""), dirs, src.Sid)) here = true;
                                if (here) mine++;
                            }
                        if (mine > 0 && mine == versions.Length) AddKeyIfExists(src.Hive, src.View, src.Sub + @"TypeLib\" + id, Leftover.R("Библиотека типов", "Type library"), true, add);
                    });
        }

        /// <summary>What the program registered itself for: "default apps", the kinds of client.</summary>
        static void Registered(List<string> dirs, List<Leftover> found, Action<Leftover> add)
        {
            foreach (var clients in RegSource.MachineAndUsers(@"SOFTWARE\Clients"))
                Try(() =>
                {
                    using (var root = Reg.Open(clients.Hive, clients.View, clients.Sub))
                        if (root != null)
                            Each(root, (kind, k) => Each(k, (name, c) =>
                            {
                                using (var cmd = c.OpenSubKey(@"shell\open\command"))
                                    if (cmd != null && PathCheck.Mentions(Reg.Str(cmd, ""), dirs, clients.Sid))
                                        AddKeyIfExists(clients.Hive, clients.View, clients.Sub + "\\" + kind + "\\" + name, Leftover.R("Программа по умолчанию", "Default program"), true, add);
                            }));
                });
            foreach (var src in RegSource.MachineAndUsers(@"SOFTWARE\RegisteredApplications"))
                Try(() =>
                {
                    using (var k = Reg.Open(src.Hive, src.View, src.Sub))
                        if (k != null)
                            foreach (string name in k.GetValueNames())
                            {
                                string to = Reg.Str(k, name).Trim('\\');
                                if (to.Length == 0) continue;
                                string prefix = src.Sub.Substring(0, src.Sub.Length - @"SOFTWARE\RegisteredApplications".Length), full = Reg.Display(src.Hive, src.View, prefix + to);
                                // It leads into a key that goes with the program.
                                if (found.Any(f => f.Kind == LeftoverKind.RegKey && f.Checked && (full + "\\").StartsWith(f.Path + "\\", StringComparison.OrdinalIgnoreCase)))
                                    add(Value(src.Hive, src.View, src.Sub, name, Leftover.R("Программа по умолчанию", "Default program"), true));
                            }
                });
        }

        // ---------- environment ----------

        static void Variables(List<string> dirs, Action<Leftover> add)
        {
            var places = new List<RegSource> { new RegSource(RegistryHive.LocalMachine, RegistryView.Registry64, @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment", null) };
            foreach (var u in Reg.UserRoots()) places.Add(new RegSource(u.Hive, RegistryView.Registry64, u.Prefix + "Environment", u.Sid));
            foreach (var src in places)
                Try(() =>
                {
                    using (var k = Reg.Open(src.Hive, src.View, src.Sub))
                        if (k != null)
                            foreach (string name in k.GetValueNames())
                            {
                                string text = k.GetValue(name, "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                                if (string.IsNullOrEmpty(text)) continue;
                                bool path = PathLists.Contains(name);
                                if (!path)
                                {
                                    if (PathCheck.Mentions(text, dirs, src.Sid) && text.IndexOf(';') < 0) add(Value(src.Hive, src.View, src.Sub, name, Leftover.R("Переменная среды", "Environment variable"), true));
                                    continue;
                                }
                                foreach (string part in text.Split(';').Where(p => p.Trim().Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
                                    if (PathCheck.Mentions(part.Trim(), dirs, src.Sid))
                                        add(new Leftover
                                        {
                                            Kind = LeftoverKind.PathEntry, Hive = src.Hive, View = src.View, SubKey = src.Sub, ValueName = name, Name = part,
                                            Path = Reg.Display(src.Hive, src.View, src.Sub) + " → " + name + ": " + part, Reason = Leftover.R("Строка в переменной ", "An entry of ") + name, Checked = true,
                                        });
                            }
                });
        }

        static readonly HashSet<string> PathLists = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Path", "PSModulePath", "CLASSPATH", "LIB", "INCLUDE", "PYTHONPATH" };

        /// <summary>Takes one folder out of PATH; all the rest stays letter for letter.</summary>
        public static void RemovePathEntry(Leftover l)
        {
            using (var k = Reg.Open(l.Hive, l.View, l.SubKey, true))
            {
                if (k == null) return;
                string text = k.GetValue(l.ValueName, "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                if (string.IsNullOrEmpty(text)) return;
                var kind = k.GetValueKind(l.ValueName);
                string now = string.Join(";", text.Split(';').Where(p => !p.Equals(l.Name, StringComparison.OrdinalIgnoreCase)));
                if (now != text) k.SetValue(l.ValueName, now, kind);
            }
        }

        public static bool HasPathEntry(Leftover l)
        {
            using (var k = Reg.Open(l.Hive, l.View, l.SubKey))
            {
                string text = k == null ? null : k.GetValue(l.ValueName, "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                return text != null && text.Split(';').Any(p => p.Equals(l.Name, StringComparison.OrdinalIgnoreCase));
            }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SendMessageTimeout(IntPtr hwnd, int msg, IntPtr w, string l, int flags, int ms, out IntPtr result);

        /// <summary>Tells the programs that are running that the variables, or what opens what, changed.</summary>
        public static void Announce(bool variables, bool types)
        {
            IntPtr r;
            if (variables) SendMessageTimeout((IntPtr)0xFFFF, 0x1A /* WM_SETTINGCHANGE */, IntPtr.Zero, "Environment", 2 /* SMTO_ABORTIFHUNG */, 1000, out r);
            if (types) SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, IntPtr.Zero, IntPtr.Zero);
        }

        [DllImport("shell32.dll")]
        static extern void SHChangeNotify(int ev, int flags, IntPtr a, IntPtr b);
    }

    /// <summary>
    /// Programs the organization installs on this PC by itself (Group Policy, Intune): removed here, they may come back with the
    /// next sign-in. Known by their Windows Installer code.
    /// </summary>
    static class Managed
    {
        public static HashSet<string> Codes()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var src in RegSource.MachineAndUsers(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Group Policy\AppMgmt"))
                Read(src, k =>
                {
                    foreach (string app in k.GetSubKeyNames())
                        using (var a = k.OpenSubKey(app)) if (a != null) { string code = Reg.Str(a, "Product ID"); if (code.Length > 0) set.Add(code); }
                });
            Read(new RegSource(RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Microsoft\EnterpriseDesktopAppManagement", null), k =>
            {
                foreach (string sid in k.GetSubKeyNames())
                    using (var m = k.OpenSubKey(sid + @"\MSI")) if (m != null) foreach (string code in m.GetSubKeyNames()) set.Add(code);
            });
            return set;
        }

        static void Read(RegSource src, Action<RegistryKey> read)
        {
            try { using (var k = Reg.Open(src.Hive, src.View, src.Sub)) if (k != null) read(k); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (System.Security.SecurityException) { }
        }
    }
}
