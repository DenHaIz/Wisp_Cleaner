using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Wisp
{
    enum Schedule { Daily = 0, Weekly = 1, LowSpace = 2 }

    /// <summary>
    /// Portable settings: WispCleaner.ini next to the exe, or %LOCALAPPDATA%\WispCleaner when that
    /// folder is read-only (e.g. Program Files). Nothing is written to the registry.
    /// Auto-clean and start-with-Windows are off until the user turns them on.
    /// </summary>
    static class Settings
    {
        public static string Theme = "dark";
        public static string Language = "";
        public static bool AutoClean;
        public static Schedule Schedule = Schedule.Weekly;
        public static int ThresholdGb = 10;
        public static bool Autostart;
        public static DateTime LastAuto = DateTime.MinValue;
        public static DateTime LastLowSpace = DateTime.MinValue;
        public static bool TrayHintShown;
        /// <summary>Size of the interface in percent, picked in the menu (0: follows the window).</summary>
        public static int UiSize;
        /// <summary>The version whose "What's new" was seen (the menu marks a new one).</summary>
        public static string NewsSeen = "";
        /// <summary>Freed according to a journal that was cleared since: the total goes on from it.</summary>
        public static long FreedBefore;
        /// <summary>The letter of the drive that is cleaned; empty: every disk of this PC.</summary>
        public static string CleanDrive = "";
        /// <summary>Folders the person told to leave alone: neither cleaning nor the file search goes in. Replaced as a whole, never changed in place.</summary>
        public static volatile string[] Excluded = new string[0];
        /// <summary>Per-item choices that differ from the catalog defaults (id → on/off).</summary>
        public static readonly Dictionary<string, bool> Items = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        static string dir;
        /// <summary>Another place for everything the program keeps (tests: never the real settings).</summary>
        internal static string TestDir { set { dir = value; } }

        /// <summary>Raised after every save (the autostart copy mirrors the settings).</summary>
        public static Action Saved;

        public static string ExePath
        {
            get { return System.Reflection.Assembly.GetEntryAssembly().Location; }
        }

        /// <summary>Folder for the .ini, the cleaning log and registry backups.</summary>
        public static string Dir
        {
            get
            {
                if (dir == null) dir = PickDir();
                return dir;
            }
        }

        public static string IniPath { get { return Path.Combine(Dir, "WispCleaner.ini"); } }
        public static string LogPath { get { return Path.Combine(Dir, "WispCleaner.log"); } }
        public static string BackupDir { get { return Path.Combine(Dir, "WispCleaner Backup"); } }

        static string PickDir()
        {
            string exeDir = Path.GetDirectoryName(ExePath);
            try
            {
                string probe = Path.Combine(exeDir, ".wisp-write-test");
                File.WriteAllText(probe, "");
                File.Delete(probe);
                return exeDir;
            }
            catch
            {
                string local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WispCleaner");
                try { Directory.CreateDirectory(local); } catch { }
                return local;
            }
        }

        /// <summary>The file is there but could not be read: it is not written over with the defaults.</summary>
        public static bool Unread { get; private set; }

        public static void Load()
        {
            string path = IniPath;
            if (!File.Exists(path)) return;
            string[] lines = null;
            // Held for a moment by an antivirus or a backup: read as empty, the next save would lose every choice (and the exclusions).
            for (int i = 0; lines == null && i < 10; i++)
                try { lines = File.ReadAllLines(path, Encoding.UTF8); }
                catch (IOException) { System.Threading.Thread.Sleep(100); }
                catch (UnauthorizedAccessException) { System.Threading.Thread.Sleep(100); }
            if (lines == null) { Unread = true; return; }
            string section = "";
            var excluded = new List<string>();
            try
            {
                foreach (string raw in lines)
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line[0] == ';') continue;
                    if (line[0] == '[' && line.EndsWith("]")) { section = line.Substring(1, line.Length - 2); continue; }
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq).Trim(), val = line.Substring(eq + 1).Trim();
                    if (section.Equals("Items", StringComparison.OrdinalIgnoreCase)) lock (Items) Items[key] = val == "1";
                    else if (section.Equals("Excluded", StringComparison.OrdinalIgnoreCase)) { if (val.Length > 0) excluded.Add(val); }
                    else Apply(key, val);
                }
            }
            catch { }
            Excluded = excluded.ToArray();
        }

        static void Apply(string key, string val)
        {
            int n;
            switch (key)
            {
                case "Theme": Theme = val; break;
                case "Language": Language = val; break;
                case "AutoClean": AutoClean = val == "1"; break;
                case "Schedule": if (int.TryParse(val, out n) && n >= 0 && n <= 2) Schedule = (Schedule)n; break;
                case "ThresholdGb": if (int.TryParse(val, out n) && n > 0) ThresholdGb = n; break;
                case "Autostart": Autostart = val == "1"; break;
                case "LastAuto": LastAuto = ParseDate(val); break;
                case "LastLowSpace": LastLowSpace = ParseDate(val); break;
                case "TrayHintShown": TrayHintShown = val == "1"; break;
                case "UiSize": if (int.TryParse(val, out n) && (n == 0 || n >= 85 && n <= 150)) UiSize = n; break;
                case "NewsSeen": NewsSeen = val; break;
                case "CleanDrive": if (val.Length == 1 && char.ToUpperInvariant(val[0]) >= 'A' && char.ToUpperInvariant(val[0]) <= 'Z') CleanDrive = val.ToUpperInvariant(); break;
                case "FreedBefore": long freed; if (long.TryParse(val, NumberStyles.None, CultureInfo.InvariantCulture, out freed)) FreedBefore = freed; break;
            }
        }

        static DateTime ParseDate(string s)
        {
            DateTime d;
            return DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out d) ? d : DateTime.MinValue;
        }

        static string FormatDate(DateTime d)
        {
            return d == DateTime.MinValue ? "" : d.ToString("o", CultureInfo.InvariantCulture);
        }

        /// <summary>Written aside and put in place whole: a power cut in the middle leaves the old settings, not half a file.</summary>
        static void Write(string path, string text)
        {
            string part = path + ".new";
            try
            {
                File.WriteAllText(part, text, new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(part, path, null, true);
                else File.Move(part, path);
            }
            catch
            {
                try { File.WriteAllText(path, text, new UTF8Encoding(false)); } catch { }
                try { File.Delete(part); } catch { }
            }
        }

        public static void Save()
        {
            if (Unread) return;
            var sb = new StringBuilder();
            sb.AppendLine("; Wisp Cleaner settings");
            sb.AppendLine("[Settings]");
            sb.AppendLine("Theme=" + Theme);
            sb.AppendLine("Language=" + Language);
            sb.AppendLine("AutoClean=" + (AutoClean ? "1" : "0"));
            sb.AppendLine("Schedule=" + (int)Schedule);
            sb.AppendLine("ThresholdGb=" + ThresholdGb);
            sb.AppendLine("Autostart=" + (Autostart ? "1" : "0"));
            sb.AppendLine("LastAuto=" + FormatDate(LastAuto));
            sb.AppendLine("LastLowSpace=" + FormatDate(LastLowSpace));
            sb.AppendLine("TrayHintShown=" + (TrayHintShown ? "1" : "0"));
            sb.AppendLine("UiSize=" + UiSize);
            sb.AppendLine("NewsSeen=" + NewsSeen);
            sb.AppendLine("CleanDrive=" + CleanDrive);
            sb.AppendLine("FreedBefore=" + FreedBefore.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("[Excluded]");
            var excluded = Excluded;
            for (int i = 0; i < excluded.Length; i++) sb.AppendLine((i + 1) + "=" + excluded[i]);
            sb.AppendLine("[Items]");
            lock (Items)
                foreach (var kv in Items) sb.AppendLine(kv.Key + "=" + (kv.Value ? "1" : "0"));
            Write(IniPath, sb.ToString());
            if (Saved != null) Saved();
        }
    }
}
