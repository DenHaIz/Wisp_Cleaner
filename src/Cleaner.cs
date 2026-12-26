using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace Wisp
{
    class CleanResult
    {
        public long Freed;
        public long Files;
        public long Failed;
        /// <summary>Stopped by the person before the end.</summary>
        public bool Stopped;
        /// <summary>Left out because their programs run (their names).</summary>
        public readonly List<string> Busy = new List<string>();
        public readonly List<string> Items = new List<string>();
    }

    /// <summary>Scans and cleans catalog items. Everything here runs on worker threads.</summary>
    static class Cleaner
    {
        /// <summary>Measures one item: collects its files (or asks the shell about the Recycle Bin).</summary>
        public static void ScanItem(CleanItem item, Func<bool> cancel)
        {
            var files = new List<FileEntry>();
            long size = 0, count = 0;
            // (Without any files of its own a running program has nothing to say here.)
            item.BusyNow = item.IsBusy() && item.ExistingRoots().Any();
            if (item.BusyNow) { }   // its program runs: nothing of it is taken
            else if (item.Special == Special.WindowsOld)
            {
                foreach (string root in item.Roots()) size += FileOps.DirSize(root, cancel);
            }
            else if (item.Special == Special.ComponentStore) { }   // asked only when the person wants to know: it takes minutes
            else if (item.Special == Special.RecycleBin)
            {
                foreach (var d in Bins(item.Drive))
                {
                    long s, n;
                    if (Native.QueryRecycleBin(d.Root, out s, out n)) { size += s; count += n; }
                }
                item.Gather(files, cancel);
                foreach (var f in files) size += f.Size;
                count += files.Count;
            }
            else if (item.Gather != null)
            {
                item.Gather(files, cancel);
                foreach (var f in files) size += f.Size;
                count = files.Count;
            }
            else
            {
                foreach (string root in item.ExistingRoots())
                {
                    if (cancel != null && cancel()) break;
                    FileOps.Collect(root, item.Patterns, item.Recursive, item.MinAgeHours, files, cancel);
                }
                foreach (var f in files) size += f.Size;
                count = files.Count;
            }
            lock (item)
            {
                item.Files = files;
                item.Size = size;
                item.Count = count;
                item.Scanned = true;
            }
        }

        static IEnumerable<LocalDrive> Bins(string drive)
        {
            return Drives.All().Where(d => drive.Length == 0 || d.Root.Equals(drive, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Scans groups side by side (one thread per group); itemDone is called from those threads
        /// after each item. Blocks until all are done.
        /// </summary>
        public static void Scan(IEnumerable<CleanGroup> groups, Action<CleanItem> itemDone, Func<bool> cancel)
        {
            var threads = new List<Thread>();
            foreach (var g in groups)
            {
                var group = g;
                var t = new Thread(() =>
                {
                    foreach (var item in group.Items)
                    {
                        if (cancel != null && cancel()) return;
                        try { ScanItem(item, cancel); } catch { item.Scanned = true; }
                        if (itemDone != null) itemDone(item);
                    }
                }) { IsBackground = true, Priority = ThreadPriority.BelowNormal };
                t.Start();
                threads.Add(t);
            }
            foreach (var t in threads) t.Join();
        }

        /// <summary>
        /// Deletes what the last scan found in the given items. progress(freedSoFar, total) is called
        /// from this thread at most every ~40 ms.
        /// </summary>
        public static CleanResult Clean(List<CleanItem> items, Action<long, long> progress, Func<bool> cancel = null)
        {
            var result = new CleanResult();
            items = items.Where(i => !i.Link).ToList();
            long total = items.Sum(i => i.Size);
            var sw = Stopwatch.StartNew();
            long lastReport = -100;
            Action report = () =>
            {
                if (progress == null || sw.ElapsedMilliseconds - lastReport < 40) return;
                lastReport = sw.ElapsedMilliseconds;
                progress(result.Freed, total);
            };

            foreach (var item in items)
            {
                if (cancel != null && cancel()) { result.Stopped = true; break; }
                long before = result.Freed;
                // (Started since the scan.)
                if (item.IsBusy()) { item.BusyNow = true; result.Busy.Add(item.Name); continue; }
                if (item.Special == Special.RecycleBin)
                {
                    foreach (var d in Bins(item.Drive))
                    {
                        long was, n, left, m;
                        // What went is what the bin does not hold any more, not what it held.
                        if (!Native.QueryRecycleBin(d.Root, out was, out n) || n == 0) continue;
                        Native.EmptyRecycleBin(d.Root);
                        if (!Native.QueryRecycleBin(d.Root, out left, out m)) continue;
                        result.Freed += Math.Max(0, was - left);
                        result.Files += Math.Max(0, n - m);
                        result.Failed += m;
                    }
                }
                {
                    List<FileEntry> files;
                    lock (item) files = item.Files;
                    var roots = item.ExistingRoots().ToList();
                    var finals = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (string r in roots) finals[FileOps.Norm(r)] = FileOps.RootFinal(r);
                    foreach (var f in files)
                    {
                        if (cancel != null && cancel()) { result.Stopped = true; break; }
                        // Only what lies under one of the item's own roots, whatever the scan list says;
                        // the real path is checked again at the moment of deletion.
                        string norm = FileOps.Norm(f.Path), root = finals.ContainsKey(norm) ? norm : CleanItem.Above(norm).FirstOrDefault(finals.ContainsKey);
                        if (root == null || FileOps.IsExcluded(f.Path)) continue;   // (excluded since the scan)
                        // The file may have been made anew since the scan (the same name in Temp, a new thumbnail
                        // cache): its age is checked again, and the size freed is what it is now.
                        long size;
                        if (!StillOld(f.Path, item.MinAgeHours, out size)) continue;
                        if (FileOps.DeleteFile(f.Path, finals[root]))
                        {
                            result.Freed += size;
                            result.Files++;
                        }
                        else result.Failed++;
                        report();
                    }
                    // Empty folders go only where everything is cleaned: with file patterns (logs only, say) or without
                    // recursion the folders are not the item's to remove.
                    if (item.After != null) try { item.After(); } catch { }
                    if (!result.Stopped && item.Gather == null && item.Recursive && (item.Patterns == null || item.Patterns.Length == 0))
                        foreach (string r in roots) FileOps.RemoveEmptyDirs(r, item.MinAgeHours);
                }
                if (result.Freed > before) result.Items.Add(item.Name);
                report();
            }
            if (progress != null) progress(result.Freed, total);
            return result;
        }

        /// <summary>The file is still there and still older than the item's age limit; size: its size now.</summary>
        static bool StillOld(string path, int minAgeHours, out long size)
        {
            size = 0;
            try
            {
                var fi = new System.IO.FileInfo(path);
                if (!fi.Exists) return false;
                size = fi.Length;
                if (minAgeHours <= 0) return true;
                DateTime cutoff = DateTime.UtcNow.AddHours(-minAgeHours);
                return fi.LastWriteTimeUtc < cutoff && fi.CreationTimeUtc < cutoff;
            }
            catch { return false; }
        }

        /// <summary>Scan + clean of the checked items without any UI (tray auto-clean and /clean).</summary>
        public static CleanResult RunUnattended()
        {
            // One unattended clean at a time on the PC: "/clean" from a task and the tray's auto-clean (or two
            // administrators' copies) would otherwise delete the same files side by side.
            using (var m = new Mutex(false, @"Global\WispCleaner.Clean"))
            {
                bool mine;
                try { mine = m.WaitOne(0); }
                catch (AbandonedMutexException) { mine = true; }
                if (!mine) return new CleanResult();
                try { return RunUnattendedNow(); }
                finally { m.ReleaseMutex(); }
            }
        }

        static CleanResult RunUnattendedNow()
        {
            var groups = CleanCatalog.Build();
            foreach (var g in groups) g.Items.RemoveAll(i => !i.Checked);
            groups.RemoveAll(g => g.Items.Count == 0);
            Scan(groups, null, null);
            var items = groups.SelectMany(g => g.Items).ToList();
            return Clean(items, null);
        }
    }
}
