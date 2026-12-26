using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;

namespace Wisp
{
    static class Native
    {
        const uint SHGFI_ICON = 0x100;
        const uint SHGFI_SMALLICON = 0x1;
        const uint SHGFI_LARGEICON = 0x0;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHFILEINFO
        {
            public IntPtr hIcon;
            public int iIcon;
            public uint dwAttributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szDisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
            public string szTypeName;
        }

        // shellapi.h packs its structures to 1 byte on 32-bit Windows only; on 64-bit they are naturally aligned.
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        struct SHQUERYRBINFO32
        {
            public int cbSize;
            public long i64Size;
            public long i64NumItems;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct SHQUERYRBINFO64
        {
            public int cbSize;
            public long i64Size;
            public long i64NumItems;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
        struct SHFILEOPSTRUCT32
        {
            public IntPtr hwnd;
            public uint wFunc;
            public string pFrom;
            public string pTo;
            public ushort fFlags;
            public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            public string lpszProgressTitle;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd;
            public uint wFunc;
            public string pFrom;
            public string pTo;
            public ushort fFlags;
            public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            public string lpszProgressTitle;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SHGetFileInfo(string path, uint fileAttributes, ref SHFILEINFO info, uint size, uint flags);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int ExtractIconEx(string file, int index, IntPtr[] large, IntPtr[] small, int count);

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool DestroyIcon(IntPtr icon);

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        public static extern int SetWindowTheme(IntPtr hwnd, string subAppName, string subIdList);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHQueryRecycleBinW")]
        static extern int SHQueryRecycleBin32(string rootPath, ref SHQUERYRBINFO32 info);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHQueryRecycleBinW")]
        static extern int SHQueryRecycleBin64(string rootPath, ref SHQUERYRBINFO64 info);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHEmptyRecycleBin(IntPtr hwnd, string rootPath, uint flags);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHFileOperationW")]
        static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHFileOperationW")]
        static extern int SHFileOperation32(ref SHFILEOPSTRUCT32 op);

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        static extern int SHLoadIndirectString(string source, StringBuilder outBuf, int outSize, IntPtr reserved);

        /// <summary>Returns the shell's small icon for a file, or null.</summary>
        public static Bitmap GetSmallIcon(string path)
        {
            var info = new SHFILEINFO();
            IntPtr r = SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf(info), SHGFI_ICON | SHGFI_SMALLICON);
            if (r == IntPtr.Zero || info.hIcon == IntPtr.Zero) return null;
            try
            {
                using (var icon = Icon.FromHandle(info.hIcon))
                    return icon.ToBitmap();
            }
            finally { DestroyIcon(info.hIcon); }
        }

        /// <summary>Icon by "file,index" (DisplayIcon of an installed program); 32 px so it stays sharp when scaled.</summary>
        public static Bitmap GetIcon(string file, int index)
        {
            var large = new IntPtr[1];
            try
            {
                if (ExtractIconEx(file, index, large, null, 1) <= 0 || large[0] == IntPtr.Zero) return null;
                using (var icon = Icon.FromHandle(large[0]))
                    return icon.ToBitmap();
            }
            catch { return null; }
            finally { if (large[0] != IntPtr.Zero) DestroyIcon(large[0]); }
        }

        /// <summary>
        /// Size and item count of this account's Recycle Bin on one drive ("D:\"). (Asked for all at once, Windows also
        /// answers for the bins of folders that are redirected to a server.)
        /// </summary>
        public static bool QueryRecycleBin(string root, out long size, out long count)
        {
            int hr;
            if (IntPtr.Size == 8)
            {
                var info = new SHQUERYRBINFO64 { cbSize = Marshal.SizeOf(typeof(SHQUERYRBINFO64)) };
                hr = SHQueryRecycleBin64(root, ref info);
                size = info.i64Size;
                count = info.i64NumItems;
            }
            else
            {
                var info = new SHQUERYRBINFO32 { cbSize = Marshal.SizeOf(typeof(SHQUERYRBINFO32)) };
                hr = SHQueryRecycleBin32(root, ref info);
                size = info.i64Size;
                count = info.i64NumItems;
            }
            if (hr != 0) { size = 0; count = 0; }
            return hr == 0;
        }

        public static bool EmptyRecycleBin(string root)
        {
            // SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND
            int hr = SHEmptyRecycleBin(IntPtr.Zero, root, 0x1 | 0x2 | 0x4);
            return hr == 0 || hr == unchecked((int)0x8000FFFF); // E_UNEXPECTED: the bin was already empty
        }

        /// <summary>Moves files or folders to the Recycle Bin without any shell UI. False if anything failed.</summary>
        public static bool MoveToRecycleBin(IEnumerable<string> paths)
        {
            return MoveToRecycleBin(paths, false);
        }

        /// <summary>
        /// As above; warnIfPermanent: what cannot go to the Recycle Bin (too big for it, a network or USB drive,
        /// the bin turned off) is not destroyed silently — Windows asks first.
        /// </summary>
        public static bool MoveToRecycleBin(IEnumerable<string> paths, bool warnIfPermanent)
        {
            var sb = new StringBuilder();
            foreach (string p in paths) sb.Append(p).Append('\0');
            if (sb.Length == 0) return true;
            sb.Append('\0');
            // FOF_SILENT | FOF_NOCONFIRMATION | FOF_ALLOWUNDO | FOF_NOERRORUI (+ FOF_WANTNUKEWARNING)
            ushort flags = (ushort)(0x0004 | 0x0010 | 0x0040 | 0x0400 | (warnIfPermanent ? 0x4000 : 0));
            if (IntPtr.Size == 4)
            {
                var op32 = new SHFILEOPSTRUCT32 { wFunc = 0x0003 /* FO_DELETE */, pFrom = sb.ToString(), fFlags = flags };
                return SHFileOperation32(ref op32) == 0 && !op32.fAnyOperationsAborted;
            }
            var op = new SHFILEOPSTRUCT { wFunc = 0x0003 /* FO_DELETE */, pFrom = sb.ToString(), fFlags = flags };
            return SHFileOperation(ref op) == 0 && !op.fAnyOperationsAborted;
        }

        /// <summary>Resolves "@{Package?ms-resource://...}" style strings; null when it cannot.</summary>
        public static string LoadIndirectString(string source)
        {
            var sb = new StringBuilder(1024);
            try
            {
                return SHLoadIndirectString(source, sb, sb.Capacity, IntPtr.Zero) == 0 ? sb.ToString() : null;
            }
            catch { return null; }
        }
    }

    /// <summary>Keeps the PC from falling asleep while a job runs (a removal half done). UI thread only.</summary>
    static class KeepAwake
    {
        [DllImport("kernel32.dll")]
        static extern uint SetThreadExecutionState(uint flags);
        const uint ES_CONTINUOUS = 0x80000000, ES_SYSTEM_REQUIRED = 0x00000001;

        static bool on;

        /// <summary>
        /// The state belongs to the calling thread, so it is set and cleared on the UI thread, which lives as long
        /// as the program does. Only idle sleep is held off: the screen still turns off, and the lid or Sleep still work.
        /// </summary>
        public static void Set(bool awake)
        {
            if (awake == on) return;
            on = awake;
            try { SetThreadExecutionState(awake ? ES_CONTINUOUS | ES_SYSTEM_REQUIRED : ES_CONTINUOUS); } catch { }
        }
    }
}
