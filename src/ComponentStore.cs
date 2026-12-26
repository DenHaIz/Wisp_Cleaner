using System;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Wisp
{
    /// <summary>
    /// The component store (WinSxS): old versions of Windows' own files, kept after every update. Deleting there by hand
    /// breaks Windows, so Windows' own tool (DISM) measures and cleans it. The plain clean-up is used, without
    /// /ResetBase: installed updates can still be uninstalled afterwards.
    /// </summary>
    static class ComponentStore
    {
        public class Info
        {
            /// <summary>What the store really takes, and the part of it that updates left behind.</summary>
            public long Actual, Old;
            public int Packages;
            public bool Recommended;
        }

        const int RestartNeeded = 3010;

        /// <summary>Measures the store: from a minute to a quarter of an hour. Null with an error, or without one when it was stopped
        /// (Windows then finishes the measurement in the background all the same, and the next one waits for it).</summary>
        public static Info Analyze(Func<bool> cancel, Action<float> progress, out string error)
        {
            string text;
            int code = Run("/Online /English /Cleanup-Image /AnalyzeComponentStore", cancel, progress, out text);
            error = null;
            if (code == Stopped) return null;
            if (code != 0 && code != RestartNeeded) { error = Reason(text, code); return null; }
            var info = Parse(text);
            if (info == null) error = L.T("ответ DISM не распознан", "DISM's answer was not understood");
            return info;
        }

        internal static Info Parse(string text)
        {
            var info = new Info
            {
                Actual = Bytes(Value(text, "Actual Size of Component Store")),
                Old = Bytes(Value(text, "Backups and Disabled Features")) + Bytes(Value(text, "Cache and Temporary Data")),
                Recommended = Value(text, "Component Store Cleanup Recommended").Equals("Yes", StringComparison.OrdinalIgnoreCase),
            };
            int.TryParse(Value(text, "Number of Reclaimable Packages"), NumberStyles.Integer, CultureInfo.InvariantCulture, out info.Packages);
            return info.Actual > 0 ? info : null;
        }

        /// <summary>Removes what newer updates have replaced. It cannot be stopped half-way. restart: Windows finishes the work at a restart.</summary>
        public static bool Clean(Action<float> progress, out string error, out bool restart)
        {
            string text;
            int code = Run("/Online /English /Cleanup-Image /StartComponentCleanup", null, progress, out text);
            restart = code == RestartNeeded;
            error = code == 0 || restart ? null : Reason(text, code);
            return error == null;
        }

        static string Value(string text, string name)
        {
            var m = Regex.Match(text, "^\\s*" + Regex.Escape(name) + "\\s*:\\s*(.*?)\\s*$", RegexOptions.Multiline);
            return m.Success ? m.Groups[1].Value : "";
        }

        /// <summary>"8.92 GB" (or "8,92 GB": the number is written the way Windows' own format settings say). DISM counts in
        /// thousands: 9 130 624 248 bytes in the servicing log are its "9.13 GB".</summary>
        static long Bytes(string s)
        {
            var m = Regex.Match(s, @"^([\d.,\s\u00A0\u202F]*\d)\s*(bytes|KB|MB|GB|TB)", RegexOptions.IgnoreCase);
            double v;
            if (!m.Success || !double.TryParse(Regex.Replace(m.Groups[1].Value, @"[\s\u00A0\u202F]", "").Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out v)) return 0;
            switch (m.Groups[2].Value.ToUpperInvariant())
            {
                case "TB": v *= 1000; goto case "GB";
                case "GB": v *= 1000; goto case "MB";
                case "MB": v *= 1000; goto case "KB";
                case "KB": v *= 1000; break;
            }
            return (long)v;
        }

        static string Reason(string text, int code)
        {
            // "Error: 740" on a line of its own, then what it means.
            var m = Regex.Match(text, @"^Error:\s*(\S+)\s+(.+?)\s*$", RegexOptions.Multiline);
            return m.Success ? m.Groups[2].Value + " (" + m.Groups[1].Value + ")" : "DISM: " + code;
        }

        const int Stopped = int.MinValue;

        static int Run(string args, Func<bool> cancel, Action<float> progress, out string text)
        {
            var psi = new ProcessStartInfo(Secure.Tool("dism.exe"), args)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.ASCII,
            };
            var all = new StringBuilder();
            using (var p = Process.Start(psi))
            {
                var reader = new System.Threading.Thread(() =>
                {
                    // Its progress is one line written over and over ("[=====  20.0%  ]"): read as it comes, not line by line.
                    var buf = new char[256];
                    int n;
                    try
                    {
                        while ((n = p.StandardOutput.Read(buf, 0, buf.Length)) > 0)
                        {
                            string part = new string(buf, 0, n);
                            lock (all) all.Append(part);
                            var m = Regex.Matches(part, @"(\d{1,3})[.,]\d%");
                            if (m.Count > 0 && progress != null) progress(Math.Min(1f, int.Parse(m[m.Count - 1].Groups[1].Value, CultureInfo.InvariantCulture) / 100f));
                        }
                    }
                    catch (System.IO.IOException) { }
                    catch (ObjectDisposedException) { }
                }) { IsBackground = true };
                reader.Start();
                bool stopped = false;
                while (!p.WaitForExit(200))
                    if (cancel != null && cancel())
                    {
                        stopped = true;
                        try { p.Kill(); } catch { }
                        p.WaitForExit(5000);
                        break;
                    }
                reader.Join(3000);
                lock (all) text = all.ToString().Replace("\r", "\n");
                return stopped ? Stopped : p.ExitCode;
            }
        }
    }
}
