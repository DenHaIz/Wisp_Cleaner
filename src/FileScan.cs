using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace Wisp
{
    class FileItem : IRowInfo, ICheckRow, ISortable
    {
        public string Path = "", Name = "", Dir = "";
        public long Size;
        public DateTime Modified;
        public int Group = -1;          // duplicate group, -1 for large files
        public bool IsHeader;           // "3 identical files" row of a duplicate group
        public int Copies;
        public FolderNode Folder;       // a folder's row ("Folders"): opened, never ticked
        /// <summary>A file of Windows or of a program, shown in "Folders" only to tell what takes the space.</summary>
        public bool Kept;
        public double Share;            // "Folders": its part of the open folder, 0..1
        public bool Checked { get; set; }
        public bool Checkable { get { return !IsHeader && Folder == null && !Kept; } }
        public RowKind RowKind { get { return IsHeader ? RowKind.Header : Kept ? RowKind.Dim : RowKind.Normal; } }
        public string Sign { get { return Folder != null ? "@folder" : IsHeader ? "" : SignOf(Name); } }
        public int Dot { get { return 0; } }

        public IComparable SortKey(int column)
        {
            if (column == 1) return Size;
            if (Folder != null || Share > 0)
            {
                if (column == 2) return Folder != null ? Folder.Files : 1L;
                if (column == 3) return Size;
                return null;
            }
            if (column == 2) return Modified;
            return null;
        }

        static readonly Dictionary<string, string> signs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        static FileItem()
        {
            foreach (var kind in new[]
            {
                "@video .mp4 .mkv .avi .mov .wmv .webm .m4v .ts .mpg .mpeg .flv .vob",
                "@camera .jpg .jpeg .png .gif .bmp .webp .heic .tif .tiff .raw .cr2 .cr3 .nef .arw .dng .psd .svg",
                "@sound .mp3 .flac .wav .m4a .ogg .aac .wma .opus",
                "@packet .zip .rar .7z .tar .gz .bz2 .xz .zst .cab .bak",
                "@disk .iso .img .vhd .vhdx .vmdk .vdi .avhdx .wim .esd .ova",
                "@apps .exe .msi .msix .msixbundle .appx .appxbundle .apk .jar",
                "@report .pdf .doc .docx .xls .xlsx .ppt .pptx .odt .rtf .txt .log .csv .djvu .epub",
                "@server .db .sqlite .mdf .ldf .bak1 .dt .1cd .pst .ost",
            })
            {
                var parts = kind.Split(' ');
                foreach (string ext in parts.Skip(1)) signs[ext] = parts[0];
            }
        }

        static string SignOf(string name)
        {
            string sign;
            try { return signs.TryGetValue(System.IO.Path.GetExtension(name), out sign) ? sign : "@file"; }
            catch (ArgumentException) { return "@file"; }
        }
    }

    /// <summary>A folder with everything in it counted: one walk, then going in and out needs none.</summary>
    class FolderNode
    {
        public string Name;
        public FolderNode Parent;
        public long Size, Files;
        public List<FolderNode> Children = new List<FolderNode>();

        public string Path { get { return Parent == null ? Name : System.IO.Path.Combine(Parent.Path, Name); } }
    }

    /// <summary>Large-file and duplicate search. Walks never follow junctions and skip system and program folders.</summary>
    static class FileScan
    {
        static readonly HashSet<string> skipNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "$Recycle.Bin", "System Volume Information", "$WinREAgent", "Recovery", "Config.Msi", "AppData", "node_modules", ".git",
        };

        static readonly List<string> skipRoots = new List<string>();

        static FileScan()
        {
            foreach (var f in new[]
            {
                Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86,
                Environment.SpecialFolder.CommonApplicationData,
            })
            {
                string p = Environment.GetFolderPath(f);
                if (!string.IsNullOrEmpty(p)) skipRoots.Add(FileOps.Norm(p));
            }
        }

        static IEnumerable<FileInfo> Walk(string root, Func<bool> cancel, Action<int> progress)
        {
            if (FileOps.IsExcluded(root)) yield break;
            var stack = new Stack<DirectoryInfo>();
            stack.Push(new DirectoryInfo(root));
            int seen = 0;
            while (stack.Count > 0)
            {
                if (cancel()) yield break;
                var dir = stack.Pop();
                List<FileSystemInfo> entries;
                try { entries = dir.EnumerateFileSystemInfos().ToList(); }
                catch { continue; }
                foreach (var e in entries)
                {
                    FileAttributes a;
                    try { a = e.Attributes; } catch { continue; }
                    if ((a & FileAttributes.ReparsePoint) != 0) continue;
                    if ((a & FileAttributes.Directory) != 0)
                    {
                        if (skipNames.Contains(e.Name)) continue;
                        if ((a & FileAttributes.System) != 0 && (a & FileAttributes.Hidden) != 0) continue;
                        string n = FileOps.Norm(e.FullName);
                        if (skipRoots.Any(r => n.Equals(r, StringComparison.OrdinalIgnoreCase)) || FileOps.IsExcluded(n)) continue;
                        stack.Push((DirectoryInfo)e);
                        continue;
                    }
                    if ((a & FileAttributes.System) != 0) continue;
                    // In the cloud (or in an archive) only: it takes no space here, reading it would download it, and
                    // deleting it here deletes it there. (RECALL_ON_DATA_ACCESS, RECALL_ON_OPEN, OFFLINE: OnlyInCloud.)
                    if (OnlyInCloud(a)) continue;
                    if (++seen % 500 == 0) progress(seen);
                    yield return (FileInfo)e;
                }
            }
            progress(seen);
        }

        static bool OnlyInCloud(FileAttributes a) { return ((int)a & (0x00400000 | 0x00040000)) != 0 || (a & FileAttributes.Offline) != 0; }

        static FileItem Item(FileInfo f)
        {
            return new FileItem { Path = f.FullName, Name = f.Name, Dir = f.DirectoryName, Size = f.Length, Modified = f.LastWriteTime };
        }

        /// <summary>
        /// The sizes of all folders under root. Everything is counted, the folders of Windows and of programs too (this
        /// only tells what takes the space); links are not followed. denied: folders that could not be opened.
        /// </summary>
        public static FolderNode Tree(string root, Func<bool> cancel, Action<int> progress, out int denied)
        {
            denied = 0;
            int seen = 0;
            var top = new FolderNode { Name = System.IO.Path.GetFullPath(root) };
            var stack = new Stack<KeyValuePair<FolderNode, DirectoryInfo>>();
            stack.Push(new KeyValuePair<FolderNode, DirectoryInfo>(top, new DirectoryInfo(root)));
            while (stack.Count > 0)
            {
                if (cancel()) return null;
                var at = stack.Pop();
                long size = 0, files = 0;
                try
                {
                    foreach (var e in at.Value.EnumerateFileSystemInfos())
                    {
                        FileAttributes a = e.Attributes;
                        // (Files kept in the cloud are links of a kind too, but real files to the person: counted as Windows lists them.)
                        if ((a & FileAttributes.Directory) != 0)
                        {
                            if ((a & FileAttributes.ReparsePoint) != 0) continue;
                            var node = new FolderNode { Name = e.Name, Parent = at.Key };
                            at.Key.Children.Add(node);
                            stack.Push(new KeyValuePair<FolderNode, DirectoryInfo>(node, (DirectoryInfo)e));
                            continue;
                        }
                        files++;
                        if (!OnlyInCloud(a)) size += ((FileInfo)e).Length;
                        if (++seen % 1000 == 0) progress(seen);
                    }
                }
                catch (UnauthorizedAccessException) { denied++; }
                catch (IOException) { denied++; }
                catch (System.Security.SecurityException) { denied++; }
                for (var n = at.Key; n != null; n = n.Parent) { n.Size += size; n.Files += files; }
            }
            progress(seen);
            return top;
        }

        /// <summary>What stands in one folder: its folders and its own files, the largest first.</summary>
        public static List<FileItem> Inside(FolderNode node, int maxFiles)
        {
            var list = new List<FileItem>();
            double all = Math.Max(1, node.Size);
            string path = node.Path;
            foreach (var c in node.Children)
                list.Add(new FileItem { Folder = c, Name = c.Name, Dir = path, Path = c.Path, Size = c.Size, Share = c.Size / all });
            bool kept = IsKept(path);
            try
            {
                var files = new List<FileItem>();
                foreach (var f in new DirectoryInfo(path).EnumerateFiles())
                {
                    try
                    {
                        var it = Item(f);
                        // Only in the cloud: deleting it here deletes it there, and frees nothing.
                        bool cloud = OnlyInCloud(f.Attributes);
                        if (cloud) it.Size = 0;
                        it.Kept = kept || cloud || (f.Attributes & FileAttributes.System) != 0;
                        it.Share = Math.Max(1e-9, it.Size / all);
                        files.Add(it);
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                list.AddRange(files.OrderByDescending(f => f.Size).Take(maxFiles));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return list.OrderByDescending(i => i.Size).ToList();
        }

        /// <summary>The folder belongs to Windows or to programs, or the person excluded it: its files are shown, not offered for deletion.</summary>
        static bool IsKept(string dir)
        {
            string n = FileOps.Norm(dir);
            return skipRoots.Any(r => n.StartsWith(r, StringComparison.OrdinalIgnoreCase)) || FileOps.IsExcluded(n) ||
                n.Split('\\').Any(p => p.Length > 0 && !p.Equals("AppData", StringComparison.OrdinalIgnoreCase) && skipNames.Contains(p));
        }

        public static List<FileItem> Large(string root, long minSize, int max, Func<bool> cancel, Action<int> progress)
        {
            var list = new List<FileItem>();
            foreach (var f in Walk(root, cancel, progress))
            {
                long len;
                try { len = f.Length; } catch { continue; }
                if (len >= minSize) list.Add(Item(f));
            }
            return list.OrderByDescending(i => i.Size).Take(max).ToList();
        }

        /// <summary>
        /// Groups of identical files: same size, then same hash of the first 64 KB, then same full MD5.
        /// Returned flat: a header row followed by the group's files, biggest waste first.
        /// </summary>
        public static List<FileItem> Duplicates(string root, long minSize, Func<bool> cancel, Action<int> progress, Action<string> stage)
        {
            var bySize = new Dictionary<long, List<FileInfo>>();
            foreach (var f in Walk(root, cancel, progress))
            {
                long len;
                try { len = f.Length; } catch { continue; }
                if (len < minSize) continue;
                List<FileInfo> l;
                if (!bySize.TryGetValue(len, out l)) bySize[len] = l = new List<FileInfo>();
                l.Add(f);
            }
            var groups = new List<List<FileInfo>>();
            var candidates = bySize.Values.Where(l => l.Count > 1).ToList();
            int done = 0, total = candidates.Sum(c => c.Count);
            using (var md5 = MD5.Create())
            {
                foreach (var sameSize in candidates)
                {
                    if (cancel()) return new List<FileItem>();
                    foreach (var byHead in sameSize.GroupBy(f => Hash(md5, f.FullName, 64 * 1024)).Where(g => g.Key != null && g.Count() > 1))
                    {
                        var members = byHead.ToList();
                        bool small = members[0].Length <= 64 * 1024;
                        var full = small ? new[] { members.AsEnumerable() } : members.GroupBy(f => Hash(md5, f.FullName, long.MaxValue)).Where(g => g.Key != null).Select(g => g.AsEnumerable()).ToArray();
                        foreach (var g in full)
                        {
                            var l = g.ToList();
                            if (l.Count > 1) groups.Add(l);
                        }
                        if (cancel()) return new List<FileItem>();
                    }
                    done += sameSize.Count;
                    stage(string.Format(L.T("Сравниваем содержимое: {0} из {1}", "Comparing contents: {0} of {1}"), done, total));
                }
            }

            var result = new List<FileItem>();
            int gi = 0;
            foreach (var g in groups.OrderByDescending(g => g[0].Length * (g.Count - 1)).Take(300))
            {
                result.Add(new FileItem { IsHeader = true, Group = gi, Size = g[0].Length, Copies = g.Count, Name = "", Path = "" });
                foreach (var f in g.OrderByDescending(f => f.LastWriteTime))
                {
                    var it = Item(f);
                    it.Group = gi;
                    result.Add(it);
                }
                gi++;
            }
            return result;
        }

        static string Hash(MD5 md5, string path, long limit)
        {
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16))
                {
                    if (limit == long.MaxValue) return Convert.ToBase64String(md5.ComputeHash(fs));
                    var buf = new byte[limit];
                    int n = 0, r;
                    while (n < buf.Length && (r = fs.Read(buf, n, buf.Length - n)) > 0) n += r;
                    return Convert.ToBase64String(md5.ComputeHash(buf, 0, n));
                }
            }
            catch { return null; }
        }
    }
}
