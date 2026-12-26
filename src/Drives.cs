using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Wisp
{
    /// <summary>A disk of this PC with a letter.</summary>
    class LocalDrive
    {
        public string Root;     // "D:\"
        public string Label = "";
        public long Total, Free;
        public string Letter { get { return Root.Substring(0, 2); } }
    }

    /// <summary>
    /// The disks of this PC. Everything the program cleans by itself is on one of them: a network drive, a shared
    /// folder a domain profile is redirected to, a disc in the DVD drive are never looked into. (Asking a server that
    /// is away whether a folder is there holds a program up for half a minute, each time.)
    /// </summary>
    static class Drives
    {
        /// <summary>Tests: folders that stand for drives' roots are not possible, so the kinds of drives are told here.</summary>
        internal static Func<char, DriveType?> TestKind;

        internal static Func<List<LocalDrive>> TestAll;

        static readonly Dictionary<char, KeyValuePair<int, DriveType>> kinds = new Dictionary<char, KeyValuePair<int, DriveType>>();

        static DriveType KindOf(char letter)
        {
            letter = char.ToUpperInvariant(letter);
            if (TestKind != null) { var t = TestKind(letter); if (t != null) return t.Value; }
            int now = Environment.TickCount;
            lock (kinds)
            {
                KeyValuePair<int, DriveType> known;
                if (kinds.TryGetValue(letter, out known) && unchecked(now - known.Key) < 5000) return known.Value;
            }
            DriveType kind;
            try { kind = new DriveInfo(letter + ":\\").DriveType; }   // (asks the PC only, never the server)
            catch { kind = DriveType.Unknown; }
            lock (kinds) kinds[letter] = new KeyValuePair<int, DriveType>(now, kind);
            return kind;
        }

        /// <summary>The path is on a disk of this PC ("C:\…"): no share, no mapped network drive. Nothing is asked of the network for it.</summary>
        public static bool IsLocal(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string p = path.StartsWith(@"\\?\") && !path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ? path.Substring(4) : path;
            if (p.Length < 3 || p[1] != ':' || p[2] != '\\' && p[2] != '/' || !char.IsLetter(p[0]) || p[0] > 127) return false;
            var k = KindOf(p[0]);
            return k == DriveType.Fixed || k == DriveType.Removable || k == DriveType.Ram;
        }

        /// <summary>A file, or a folder, that is on a disk of this PC and there. (For paths out of the registry: they may name any server.)</summary>
        public static bool HasFile(string path) { return IsLocal(path) && File.Exists(path); }
        public static bool HasDir(string path) { return IsLocal(path) && Directory.Exists(path); }

        /// <summary>The disks with letters that can be read now, by letter.</summary>
        public static List<LocalDrive> All()
        {
            if (TestAll != null) return TestAll();
            var list = new List<LocalDrive>();
            DriveInfo[] all;
            try { all = DriveInfo.GetDrives(); }
            catch { return list; }
            foreach (var d in all)
            {
                try
                {
                    // (The kind first: whether a network drive is ready is a question to its server.)
                    if (!IsLocal(d.Name) || !d.IsReady) continue;
                    list.Add(new LocalDrive { Root = d.Name.ToUpperInvariant(), Label = d.VolumeLabel ?? "", Total = d.TotalSize, Free = d.TotalFreeSpace });
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return list.OrderBy(d => d.Root, StringComparer.Ordinal).ToList();
        }

        /// <summary>The drive of the person's choice ("D:\"), "" for all of them.</summary>
        public static string Chosen { get { return Settings.CleanDrive.Length == 1 ? Settings.CleanDrive + ":\\" : ""; } }

        /// <summary>
        /// Whether something lies on a drive; "": on any disk of this PC. Where it really is counts: a profile folder
        /// moved to D: behind a link at its old place is on D:.
        /// </summary>
        public static bool Holds(string drive, string path)
        {
            if (!IsLocal(path)) return false;
            string real = null;
            try { real = Secure.FinalPath(path); } catch { }
            // (Behind a link there may be a share as well.)
            if (real != null && real.StartsWith(@"\\") && !real.StartsWith(@"\\?\")) return false;
            if (string.IsNullOrEmpty(drive)) return real == null || real.StartsWith(@"\\?\") || IsLocal(real);
            string at = real == null || real.StartsWith(@"\\?\") ? path : real;
            return at.StartsWith(drive, StringComparison.OrdinalIgnoreCase);
        }
    }
}
