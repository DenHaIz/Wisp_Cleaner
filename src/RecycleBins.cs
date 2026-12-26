using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Wisp
{
    /// <summary>
    /// The Recycle Bins as folders: X:\$Recycle.Bin\SID, one for every account on every drive. Windows empties only
    /// the bin of the account that asks; those of the other users of the PC (and of accounts deleted long ago) grow
    /// until somebody signs in and thinks of it. "$I…" tells what was deleted and when, "$R…" is the thing itself.
    /// </summary>
    static class RecycleBins
    {
        /// <summary>The bins on a drive ("": on every disk of this PC) of the accounts asked for.</summary>
        public static IEnumerable<string> Of(string drive, Func<string, bool> whose)
        {
            if (!Secure.IsElevated) yield break;
            foreach (var d in Drives.All())
            {
                if (drive.Length > 0 && !d.Root.Equals(drive, StringComparison.OrdinalIgnoreCase)) continue;
                string[] all;
                try { all = Directory.GetDirectories(Path.Combine(d.Root, "$Recycle.Bin"), "S-1-*"); }
                catch (IOException) { continue; }
                catch (UnauthorizedAccessException) { continue; }
                foreach (string bin in all) if (whose(Path.GetFileName(bin))) yield return bin;
            }
        }

        static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

        /// <summary>The person at the PC, when the program runs as another account (an administrator typed in at UAC): their bin is not this account's.</summary>
        public static IEnumerable<string> OfShell(string drive)
        {
            return string.IsNullOrEmpty(Secure.ShellSid) || Same(Secure.ShellSid, Secure.SelfSid) ? new string[0] : Of(drive, s => Same(s, Secure.ShellSid));
        }

        public static IEnumerable<string> OfOthers(string drive)
        {
            return Of(drive, s => !Same(s, Secure.SelfSid) && !Same(s, Secure.ShellSid));
        }

        /// <summary>What was put into these bins longer ago than that; a deleted folder with everything in it.</summary>
        public static void Collect(IEnumerable<string> bins, int days, List<FileEntry> into, Func<bool> cancel)
        {
            var before = DateTime.UtcNow.AddDays(-days);
            foreach (string bin in bins)
            {
                if (!FileOps.IsSafeRoot(bin) || FileOps.IsExcluded(bin)) continue;
                FileInfo[] notes;
                try { notes = new DirectoryInfo(bin).GetFiles("$I*"); }
                catch (IOException) { continue; }
                catch (UnauthorizedAccessException) { continue; }
                foreach (var note in notes)
                {
                    if (cancel != null && cancel()) return;
                    try
                    {
                        // (The note is written at the moment of deletion; the thing keeps the dates it had.)
                        if (days > 0 && (note.LastWriteTimeUtc > before || note.CreationTimeUtc > before)) continue;
                        string thing = Path.Combine(bin, "$R" + note.Name.Substring(2));
                        // (The note itself goes last, in Sweep, when the thing is gone: without it what could not be deleted would
                        // stay on the disk, seen by nobody.)
                        if (File.Exists(thing)) into.Add(new FileEntry { Path = thing, Size = new FileInfo(thing).Length });
                        else if (Directory.Exists(thing)) FileOps.Collect(thing, null, true, 0, into, cancel);
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }

        /// <summary>
        /// After the files: a deleted folder nothing is left in, and the note of every thing that is gone. A folder with something
        /// left in it (a file in use) keeps its note, so it is still in the bin to be seen, restored or emptied later.
        /// </summary>
        public static void Sweep(IEnumerable<string> bins, int days)
        {
            var before = DateTime.UtcNow.AddDays(-days);
            foreach (string bin in bins)
            {
                string final = FileOps.IsExcluded(bin) ? null : FileOps.RootFinal(bin);
                if (final == null) continue;
                FileInfo[] notes;
                try { notes = new DirectoryInfo(bin).GetFiles("$I*"); }
                catch (IOException) { continue; }
                catch (UnauthorizedAccessException) { continue; }
                foreach (var note in notes)
                    try
                    {
                        if (days > 0 && (note.LastWriteTimeUtc > before || note.CreationTimeUtc > before)) continue;
                        // (Windows writes the note first and moves the thing after it.)
                        if ((DateTime.UtcNow - note.CreationTimeUtc).TotalSeconds < 10) continue;
                        string thing = Path.Combine(bin, "$R" + note.Name.Substring(2));
                        if (Directory.Exists(thing) && (File.GetAttributes(thing) & FileAttributes.ReparsePoint) == 0)
                        {
                            var left = new List<FileEntry>();
                            FileOps.Collect(thing, null, true, 0, left);
                            if (left.Count > 0) continue;
                            FileOps.RemoveEmptyDirs(thing, 0);
                            Secure.Delete(thing, final);   // (not when something is left in it)
                        }
                        if (Secure.Gone(thing)) Secure.Delete(note.FullName, final);
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
            }
        }
    }
}
