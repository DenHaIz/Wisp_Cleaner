using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Wisp
{
    /// <summary>
    /// Operations that must stay safe while the app runs as administrator:
    /// deleting through a handle whose real path is verified (no junction/symlink tricks between
    /// scan and delete), and starting user programs without administrator rights.
    /// </summary>
    static class Secure
    {
        const uint DELETE = 0x00010000, FILE_READ_ATTRIBUTES = 0x0080, FILE_WRITE_ATTRIBUTES = 0x0100;
        const uint FILE_SHARE_ALL = 0x1 | 0x2 | 0x4;
        const uint OPEN_EXISTING = 3;
        const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000, FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
        const int FileBasicInfo = 0, FileDispositionInfo = 4, FileDispositionInfoEx = 21;

        [StructLayout(LayoutKind.Sequential)]
        struct BY_HANDLE_FILE_INFORMATION
        {
            public uint dwFileAttributes;
            // FILETIME is two DWORDs (4-byte aligned), not a long.
            public uint ftCreationLow, ftCreationHigh, ftLastAccessLow, ftLastAccessHigh, ftLastWriteLow, ftLastWriteHigh;
            public uint dwVolumeSerialNumber, nFileSizeHigh, nFileSizeLow, nNumberOfLinks, nFileIndexHigh, nFileIndexLow;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct FILE_BASIC_INFO
        {
            public long CreationTime, LastAccessTime, LastWriteTime, ChangeTime;
            public uint FileAttributes;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern uint GetFinalPathNameByHandle(SafeFileHandle h, StringBuilder path, uint size, uint flags);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandle(SafeFileHandle h, out BY_HANDLE_FILE_INFORMATION info);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetFileInformationByHandle(SafeFileHandle h, int cls, ref uint info, uint size);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetFileInformationByHandle(SafeFileHandle h, int cls, ref FILE_BASIC_INFO info, uint size);

        static string Final(SafeFileHandle h)
        {
            // A volume mounted into a folder without a letter of its own (the profile containers of a domain, FSLogix) has
            // no "C:\…" name: its own one then (VOLUME_NAME_GUID), the same for the folder and for what is in it.
            return Final(h, 0) ?? Final(h, 1);
        }

        static string Final(SafeFileHandle h, uint kind)
        {
            var sb = new StringBuilder(1024);
            uint n = GetFinalPathNameByHandle(h, sb, (uint)sb.Capacity, kind);
            if (n >= sb.Capacity)
            {
                // A longer path: n is the size it needs.
                sb = new StringBuilder((int)n + 1);
                n = GetFinalPathNameByHandle(h, sb, (uint)sb.Capacity, kind);
            }
            if (n == 0 || n >= sb.Capacity) return null;
            string p = sb.ToString();
            if (p.StartsWith(@"\\?\UNC\")) p = @"\\" + p.Substring(8);
            else if (p.StartsWith(@"\\?\") && !p.StartsWith(@"\\?\Volume", StringComparison.OrdinalIgnoreCase)) p = p.Substring(4);
            return p.TrimEnd('\\') + "\\";
        }

        /// <summary>The real location of a folder (junctions resolved), with a trailing backslash; null if it cannot be opened.</summary>
        public static string FinalPath(string dir)
        {
            using (var h = CreateFile(dir, FILE_READ_ATTRIBUTES, FILE_SHARE_ALL, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero))
                return h.IsInvalid ? null : Final(h);
        }

        /// <summary>
        /// Deletes a file or an empty folder only if, at the moment of deletion, the object itself is
        /// not a reparse point and its real path lies inside rootFinal (from FinalPath). Read-only
        /// files are deleted too. False when it is locked, protected or outside the root.
        /// </summary>
        public static bool Delete(string path, string rootFinal)
        {
            bool inUse;
            return Delete(path, rootFinal, out inUse);
        }

        /// <summary>
        /// As <see cref="Delete(string, string)"/>; inUse is true only when the file was not deleted because
        /// it is open or running (sharing/lock violation, a mapped program image) and it surely lies inside
        /// rootFinal — the one case where deleting it at the next restart is right.
        /// </summary>
        public static bool Delete(string path, string rootFinal, out bool inUse)
        {
            inUse = false;
            if (rootFinal == null) return false;
            using (var h = CreateFile(path, DELETE | FILE_READ_ATTRIBUTES | FILE_WRITE_ATTRIBUTES, FILE_SHARE_ALL, IntPtr.Zero, OPEN_EXISTING,
                       FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero))
            {
                if (h.IsInvalid)
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err == 32 || err == 33) inUse = InsideByParent(path, rootFinal);   // sharing / lock violation
                    return false;
                }
                BY_HANDLE_FILE_INFORMATION info;
                if (!GetFileInformationByHandle(h, out info) || (info.dwFileAttributes & 0x400) != 0) return false;
                string real = Final(h);
                if (real == null || real.Length <= rootFinal.Length || !real.StartsWith(rootFinal, StringComparison.OrdinalIgnoreCase)) return false;

                // DELETE | POSIX_SEMANTICS | IGNORE_READONLY_ATTRIBUTE (Windows 10 1809+)
                uint flags = 0x1 | 0x2 | 0x10;
                if (SetFileInformationByHandle(h, FileDispositionInfoEx, ref flags, 4)) return true;
                int exErr = Marshal.GetLastWin32Error();
                if (exErr != 87 && exErr != 50 && exErr != 1)
                {
                    // Supported but refused — a running program's image, mostly; the attributes stay as they were.
                    // A folder that is not empty (145) is not "in use".
                    inUse = exErr != 145;
                    return false;
                }
                // Older systems (no FileDispositionInfoEx): clear read-only, then the classic disposition.
                if ((info.dwFileAttributes & 0x1) != 0)
                {
                    var basic = new FILE_BASIC_INFO { FileAttributes = (info.dwFileAttributes & ~0x1u & ~0x4u & ~0x2u) | 0 };
                    if (basic.FileAttributes == 0) basic.FileAttributes = (info.dwFileAttributes & 0x10) != 0 ? 0x10u : 0x80u;
                    SetFileInformationByHandle(h, FileBasicInfo, ref basic, (uint)Marshal.SizeOf(typeof(FILE_BASIC_INFO)));
                }
                uint del = 1;
                if (SetFileInformationByHandle(h, FileDispositionInfo, ref del, 4)) return true;
                // Opened for deletion and checked, but Windows refuses: a running program's image, mostly.
                // A folder that is not empty (145) is not "in use".
                inUse = Marshal.GetLastWin32Error() != 145;
                return false;
            }
        }

        /// <summary>The object is no reparse point and its folder's real path lies inside rootFinal.</summary>
        static bool InsideByParent(string path, string rootFinal)
        {
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return false;
                string parent = FinalPath(Path.GetDirectoryName(path.TrimEnd('\\')));
                return parent != null && parent.StartsWith(rootFinal, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern uint GetFileAttributes(string path);

        /// <summary>
        /// True only when Windows says the file or folder is not there (ERROR_FILE_NOT_FOUND / PATH_NOT_FOUND).
        /// "Access denied", a path too long or a driver refusing to tell is not "gone" — File.Exists would say it is.
        /// </summary>
        public static bool Gone(string path)
        {
            if (string.IsNullOrEmpty(path)) return true;
            string p = path.Length >= 240 && !path.StartsWith(@"\\") ? @"\\?\" + path : path;
            if (GetFileAttributes(p) != 0xFFFFFFFF) return false;
            int err = Marshal.GetLastWin32Error();
            return err == 2 || err == 3;
        }

        // ---------- who may change a folder ----------

        static readonly string[] trustedSids =
        {
            "S-1-5-18",            // SYSTEM
            "S-1-5-32-544",        // Administrators
            "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464",   // TrustedInstaller
        };

        static bool Trusted(IdentityReference id)
        {
            string sid = id == null ? "" : id.Value;
            foreach (string t in trustedSids) if (sid == t) return true;
            return SelfTrusted && string.Equals(sid, SelfSid, StringComparison.OrdinalIgnoreCase);
        }

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool GetTokenInformation(IntPtr token, int cls, out int info, int size, out int needed);

        static int selfTrusted = -1;

        /// <summary>
        /// Whether this program's own account counts as "administrators only". Not with ordinary UAC: the elevated
        /// program and everything the same person runs without administrator rights share one account, so what it may
        /// change, any program of theirs may. It does when no such half exists (UAC is off, the built-in
        /// administrator), or when the elevated account is not the one at the PC: another administrator typed in at
        /// UAC, or the system-managed account of Windows' administrator protection.
        /// </summary>
        static bool SelfTrusted
        {
            get
            {
                if (selfTrusted < 0)
                {
                    bool yes = false;
                    if (IsElevated)
                        using (var me = WindowsIdentity.GetCurrent())
                        {
                            int type, needed;
                            // TokenElevationType 1: a whole token, there is no limited half.
                            yes = GetTokenInformation(me.Token, 18, out type, 4, out needed) && type == 1 ||
                                  !string.IsNullOrEmpty(ShellSid) && !string.Equals(ShellSid, SelfSid, StringComparison.OrdinalIgnoreCase);
                        }
                    selfTrusted = yes ? 1 : 0;
                }
                return selfTrusted == 1;
            }
        }

        /// <summary>Someone other than administrators and the system owns the object or is granted one of these rights on it.</summary>
        static bool OthersMay(string path, bool isDir, FileSystemRights rights)
        {
            FileSystemSecurity sec = isDir
                ? (FileSystemSecurity)Directory.GetAccessControl(path, AccessControlSections.Access | AccessControlSections.Owner)
                : File.GetAccessControl(path, AccessControlSections.Access | AccessControlSections.Owner);
            if (!Trusted(sec.GetOwner(typeof(SecurityIdentifier)))) return true;   // an owner may rewrite the rights
            rights |= FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;
            foreach (FileSystemAccessRule r in sec.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            {
                if (r.AccessControlType != AccessControlType.Allow) continue;
                if ((r.PropagationFlags & PropagationFlags.InheritOnly) != 0) continue;   // meant for what is inside
                if ((r.FileSystemRights & rights) != 0 && !Trusted(r.IdentityReference)) return true;
            }
            return false;
        }

        /// <summary>
        /// Only administrators and the system can rename or replace the folders on the way to this path. A delete
        /// queued for the restart is done by the system by path: if a user could swap a folder on the way for a
        /// junction before then, the system would delete a file of their choosing. False when unsure.
        /// </summary>
        public static bool OnlyAdminsCanMove(string path)
        {
            try
            {
                string dir = Path.GetDirectoryName(Path.GetFullPath(path).TrimEnd('\\'));
                while (!string.IsNullOrEmpty(dir) && dir.Length > 3)
                {
                    string parent = Path.GetDirectoryName(dir);
                    if (OthersMay(dir, true, FileSystemRights.Delete)) return false;
                    if (parent != null && OthersMay(parent, true, FileSystemRights.DeleteSubdirectoriesAndFiles)) return false;
                    dir = parent;
                }
                return true;
            }
            catch { return false; }
        }

        /// <summary>
        /// Only administrators and the system can change this file and the folders above it up to root: a .reg
        /// file imported as administrator must not be one a user could have rewritten. False when unsure.
        /// </summary>
        public static bool OnlyAdminsCanWrite(string file, string root)
        {
            try
            {
                const FileSystemRights write = FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.Delete;
                if (HasReparsePoint(file) || OthersMay(file, false, write)) return false;
                string dir = Path.GetDirectoryName(Path.GetFullPath(file));
                while (dir != null && FileOps.IsUnder(dir, root))
                {
                    if (OthersMay(dir, true, write | FileSystemRights.DeleteSubdirectoriesAndFiles)) return false;
                    if (FileOps.SamePath(dir, root)) return true;
                    dir = Path.GetDirectoryName(dir);
                }
                return false;
            }
            catch { return false; }
        }

        /// <summary>The file or folder belongs to this account.</summary>
        public static bool OwnedBy(string dir, string sid)
        {
            try
            {
                var owner = Directory.GetAccessControl(dir, AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier));
                return owner != null && string.Equals(owner.Value, sid, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        /// <summary>Only administrators and the system can change what is in this folder (no link, no one else's write rights).</summary>
        public static bool OnlyAdminsCanChange(string dir)
        {
            try
            {
                return !HasReparsePoint(dir) && !OthersMay(dir, true, FileSystemRights.WriteData | FileSystemRights.AppendData |
                                                                    FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles);
            }
            catch { return false; }
        }

        /// <summary>
        /// Gives the folder rights of its own: administrators and the system change it, users only read. Registry
        /// backups are imported as administrator later; next to a portable exe in Downloads anyone could edit them.
        /// </summary>
        public static void Harden(string dir)
        {
            if (!IsElevated) return;
            var sec = new DirectorySecurity();
            sec.SetAccessRuleProtection(true, false);
            var inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            foreach (string sid in new[] { "S-1-5-18", "S-1-5-32-544" })
                sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid), FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier("S-1-5-32-545"), FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));
            sec.SetOwner(new SecurityIdentifier("S-1-5-32-544"));
            Directory.SetAccessControl(dir, sec);
        }

        /// <summary>True when the path or any folder above it is a junction or symbolic link.</summary>
        public static bool HasReparsePoint(string path)
        {
            try
            {
                string p = Path.GetFullPath(path).TrimEnd('\\');
                while (!string.IsNullOrEmpty(p) && p.Length > 3)
                {
                    if ((File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0) return true;
                    p = Path.GetDirectoryName(p);
                }
                return false;
            }
            catch { return true; }
        }

        // ---------- starting programs without administrator rights ----------

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct STARTUPINFO
        {
            public int cb;
            public string lpReserved, lpDesktop, lpTitle;
            public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
            public short wShowWindow, cbReserved2;
            public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct PROCESS_INFORMATION
        {
            public IntPtr hProcess, hThread;
            public int dwProcessId, dwThreadId;
        }

        [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)] static extern uint WaitForSingleObject(IntPtr h, uint ms);
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool DuplicateTokenEx(IntPtr token, uint access, IntPtr attrs, int level, int type, out IntPtr newToken);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool CreateProcessWithTokenW(IntPtr token, int logonFlags, string app, StringBuilder cmd, int flags,
            IntPtr env, string dir, ref STARTUPINFO si, out PROCESS_INFORMATION pi);

        /// <summary>
        /// Full path of a Windows tool or a bare program name from an uninstall command ("MsiExec.exe",
        /// "rundll32"). A bare name would be looked up in this exe's own folder first — usually Downloads,
        /// where a planted reg.exe or powershell.exe would then run as administrator.
        /// </summary>
        public static string Tool(string name)
        {
            if (string.IsNullOrEmpty(name) || Path.IsPathRooted(name) || name.IndexOfAny(new[] { '\\', '/' }) >= 0) return name;
            string sys = Environment.SystemDirectory, win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            foreach (string dir in new[] { sys, win, Path.Combine(sys, @"WindowsPowerShell\v1.0") })
                foreach (string n in Path.HasExtension(name) ? new[] { name } : new[] { name + ".exe", name })
                {
                    try
                    {
                        string p = Path.Combine(dir, n);
                        if (File.Exists(p)) return p;
                    }
                    catch { }
                }
            return name;
        }

        public static bool IsElevated
        {
            get
            {
                try { return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); }
                catch { return false; }
            }
        }

        /// <summary>
        /// Starts a program with the signed-in user's normal rights (the shell's token), so browsers
        /// and per-user uninstallers never run as administrator. When this app is not elevated it is a
        /// plain start. Returns a process handle the caller must close (IntPtr.Zero if not needed / failed).
        /// </summary>
        public static IntPtr StartAsUser(string exe, string args, bool wantHandle)
        {
            exe = Tool(exe);
            if (!IsElevated)
            {
                var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false });
                if (!wantHandle || p == null) return IntPtr.Zero;
                return OpenProcess(0x00100000 /* SYNCHRONIZE */, false, p.Id);
            }
            IntPtr shell = GetShellWindow();
            if (shell == IntPtr.Zero) throw new InvalidOperationException(L.T("Проводник Windows не запущен", "Windows Explorer is not running"));
            int pid;
            GetWindowThreadProcessId(shell, out pid);
            string dir = Path.IsPathRooted(exe) ? Path.GetDirectoryName(exe) : null;
            IntPtr proc, token = IntPtr.Zero, primary = IntPtr.Zero;
            // Explorer of another account (administrator protection's own account, or another administrator typed in
            // at UAC): opening it may need the debug privilege, and its token may still refuse — then Task Scheduler
            // starts the program in that user's session instead.
            using (Privileges("SeDebugPrivilege"))
                proc = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
            try
            {
                if (proc == IntPtr.Zero || !OpenProcessToken(proc, 0x0002 /* TOKEN_DUPLICATE */, out token) ||
                    // TOKEN_QUERY | TOKEN_ASSIGN_PRIMARY | TOKEN_DUPLICATE | TOKEN_ADJUST_DEFAULT | TOKEN_ADJUST_SESSIONID
                    !DuplicateTokenEx(token, 0x0008 | 0x0001 | 0x0002 | 0x0080 | 0x0100, IntPtr.Zero, 2, 1, out primary))
                    return StartThroughTask(exe, args, dir, wantHandle, new Win32Exception());
                var si = new STARTUPINFO { cb = Marshal.SizeOf(typeof(STARTUPINFO)) };
                PROCESS_INFORMATION pi;
                var cmd = new StringBuilder("\"" + exe + "\"" + (string.IsNullOrEmpty(args) ? "" : " " + args));
                if (!CreateProcessWithTokenW(primary, 0, null, cmd, 0, IntPtr.Zero, dir, ref si, out pi))
                {
                    var err = new Win32Exception();
                    // 2/3: no such program; 740: it needs administrator rights — the task would fail the same way.
                    if (err.NativeErrorCode == 2 || err.NativeErrorCode == 3 || err.NativeErrorCode == 740) throw err;
                    return StartThroughTask(exe, args, dir, wantHandle, err);
                }
                CloseHandle(pi.hThread);
                if (wantHandle) return pi.hProcess;
                CloseHandle(pi.hProcess);
                return IntPtr.Zero;
            }
            finally
            {
                if (primary != IntPtr.Zero) CloseHandle(primary);
                if (token != IntPtr.Zero) CloseHandle(token);
                if (proc != IntPtr.Zero) CloseHandle(proc);
            }
        }

        static IntPtr StartThroughTask(string exe, string args, string dir, bool wantHandle, Exception first)
        {
            string sid = ShellSid;
            if (string.IsNullOrEmpty(sid)) throw first;
            int pid = TaskScheduler.RunAsUser(sid, exe, args, dir);
            if (pid == 0) throw new InvalidOperationException(L.T("программа не запустилась от имени пользователя", "the program did not start as the user"));
            return wantHandle ? OpenProcess(0x00100000 /* SYNCHRONIZE */ | 0x1000, false, pid) : IntPtr.Zero;
        }

        // ---------- privileges ----------

        [StructLayout(LayoutKind.Sequential)]
        struct LUID { public uint Low; public int High; }

        [StructLayout(LayoutKind.Sequential)]
        struct TOKEN_PRIVILEGES { public uint Count; public LUID Luid; public uint Attributes; }

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool LookupPrivilegeValue(string system, string name, out LUID luid);
        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TOKEN_PRIVILEGES state, uint length, ref TOKEN_PRIVILEGES previous, out uint returned);
        [DllImport("kernel32.dll")]
        static extern IntPtr GetCurrentProcess();

        static readonly object privilegeLock = new object();

        /// <summary>
        /// Turns these privileges on until the result is disposed, then back to how they were. They are never left
        /// on: with SeRestorePrivilege on, deleting with backup semantics would ignore every file's rights.
        /// </summary>
        public static IDisposable Privileges(params string[] names)
        {
            var undo = new List<TOKEN_PRIVILEGES>();
            IntPtr token;
            if (!IsElevated || !OpenProcessToken(GetCurrentProcess(), 0x0020 | 0x0008 /* ADJUST_PRIVILEGES | QUERY */, out token))
                return new Undo(null);
            System.Threading.Monitor.Enter(privilegeLock);
            foreach (string name in names)
            {
                var tp = new TOKEN_PRIVILEGES { Count = 1, Attributes = 0x2 /* SE_PRIVILEGE_ENABLED */ };
                if (!LookupPrivilegeValue(null, name, out tp.Luid)) continue;
                var prev = new TOKEN_PRIVILEGES();
                uint size;
                // previous.Count is 0 when nothing changed (already on, or not held at all).
                if (AdjustTokenPrivileges(token, false, ref tp, (uint)Marshal.SizeOf(typeof(TOKEN_PRIVILEGES)), ref prev, out size) && prev.Count == 1)
                    undo.Add(prev);
            }
            return new Undo(() =>
            {
                try
                {
                    foreach (var p in undo)
                    {
                        var back = p;
                        var ignored = new TOKEN_PRIVILEGES();
                        uint size;
                        AdjustTokenPrivileges(token, false, ref back, (uint)Marshal.SizeOf(typeof(TOKEN_PRIVILEGES)), ref ignored, out size);
                    }
                }
                finally
                {
                    CloseHandle(token);
                    System.Threading.Monitor.Exit(privilegeLock);
                }
            });
        }

        class Undo : IDisposable
        {
            Action action;
            public Undo(Action a) { action = a; }
            public void Dispose()
            {
                var a = action;
                action = null;
                if (a != null) a();
            }
        }

        public static void WaitAndClose(IntPtr process)
        {
            if (process == IntPtr.Zero) return;
            WaitForSingleObject(process, 0xFFFFFFFF);
            CloseHandle(process);
        }

        // ---------- who is who ----------

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);

        static string selfSid, shellSid;
        static bool shellKnown;

        /// <summary>The account this app runs as.</summary>
        public static string SelfSid
        {
            get
            {
                if (selfSid == null)
                {
                    try { selfSid = WindowsIdentity.GetCurrent().User.Value; } catch { selfSid = ""; }
                }
                return selfSid;
            }
        }

        /// <summary>
        /// The signed-in user whose desktop this is (owner of Explorer). It differs from SelfSid when
        /// the UAC prompt was answered with another account's password. Null if Explorer is not running.
        /// </summary>
        public static string ShellSid
        {
            get
            {
                if (!shellKnown)
                {
                    int pid;
                    IntPtr shell = GetShellWindow();
                    if (shell != IntPtr.Zero && GetWindowThreadProcessId(shell, out pid) != 0)
                    {
                        using (Privileges("SeDebugPrivilege")) shellSid = OwnerSid(pid);
                        // Another account's Explorer may not let its token be read: ask who is signed in to its session.
                        int session;
                        if (shellSid == null && ProcessIdToSessionId(pid, out session)) shellSid = SessionUserSid(session);
                    }
                    // Explorer not running (yet): ask again next time instead of remembering "nobody".
                    shellKnown = shellSid != null;
                }
                return shellSid;
            }
        }

        [DllImport("kernel32.dll")]
        static extern bool ProcessIdToSessionId(int pid, out int session);
        [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool WTSQuerySessionInformation(IntPtr server, int session, int infoClass, out IntPtr buffer, out int bytes);
        [DllImport("wtsapi32.dll")]
        static extern void WTSFreeMemory(IntPtr memory);

        static string SessionText(int session, int infoClass)
        {
            IntPtr buf;
            int bytes;
            if (!WTSQuerySessionInformation(IntPtr.Zero, session, infoClass, out buf, out bytes) || buf == IntPtr.Zero) return null;
            try { return Marshal.PtrToStringUni(buf); }
            finally { WTSFreeMemory(buf); }
        }

        /// <summary>SID of the user signed in to a Windows session; null when it cannot be told.</summary>
        static string SessionUserSid(int session)
        {
            try
            {
                string user = SessionText(session, 5 /* WTSUserName */), domain = SessionText(session, 7 /* WTSDomainName */);
                if (string.IsNullOrEmpty(user)) return null;
                var account = string.IsNullOrEmpty(domain) ? new NTAccount(user) : new NTAccount(domain, user);
                return account.Translate(typeof(SecurityIdentifier)).Value;
            }
            catch { return null; }
        }

        /// <summary>SID of the account a process runs as; null when it cannot be read.</summary>
        public static string OwnerSid(int pid)
        {
            IntPtr proc = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
            if (proc == IntPtr.Zero) return null;
            IntPtr token = IntPtr.Zero;
            try
            {
                if (!OpenProcessToken(proc, 0x0008 /* TOKEN_QUERY */, out token)) return null;
                using (var id = new WindowsIdentity(token)) return id.User != null ? id.User.Value : null;
            }
            catch { return null; }
            finally
            {
                if (token != IntPtr.Zero) CloseHandle(token);
                CloseHandle(proc);
            }
        }

        /// <summary>Full path of a process's executable; null when it cannot be read.</summary>
        public static string ImagePath(int pid)
        {
            IntPtr proc = OpenProcess(0x1000, false, pid);
            if (proc == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return QueryFullProcessImageName(proc, 0, sb, ref size) ? sb.ToString(0, size) : null;
            }
            finally { CloseHandle(proc); }
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool MoveFileEx(string from, string to, int flags);

        /// <summary>Schedules a locked file or an empty folder for deletion at the next restart (administrator only).</summary>
        public static bool DeleteOnReboot(string path)
        {
            // The system deletes it by path at the restart: only where no user can swap a folder on the way.
            if (!OnlyAdminsCanMove(path)) return false;
            return MoveFileEx(path, null, 0x4 /* MOVEFILE_DELAY_UNTIL_REBOOT */);
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetProcessInformation(IntPtr process, int cls, out uint info, uint size);

        /// <summary>
        /// True for a protected process (antivirus self-defense, system services): Windows does not let even
        /// an administrator end it or touch its files.
        /// </summary>
        public static bool IsProtectedProcess(int pid)
        {
            IntPtr proc = OpenProcess(0x1000, false, pid);
            if (proc == IntPtr.Zero) return false;
            try
            {
                uint level;
                // ProcessProtectionLevelInfo (Windows 8+); PROTECTION_LEVEL_NONE = 0xFFFFFFFE
                return GetProcessInformation(proc, 7, out level, 4) && level != 0xFFFFFFFE;
            }
            catch (EntryPointNotFoundException) { return false; }
            finally { CloseHandle(proc); }
        }

        // ---------- Restart Manager: who holds a file ----------

        [StructLayout(LayoutKind.Sequential)]
        struct RM_UNIQUE_PROCESS
        {
            public int dwProcessId;
            public System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct RM_PROCESS_INFO
        {
            public RM_UNIQUE_PROCESS Process;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strAppName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string strServiceShortName;
            public int ApplicationType;
            public uint AppStatus;
            public uint TSSessionId;
            [MarshalAs(UnmanagedType.Bool)] public bool bRestartable;
        }

        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        static extern int RmStartSession(out uint session, int flags, StringBuilder key);
        [DllImport("rstrtmgr.dll")]
        static extern int RmEndSession(uint session);
        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        static extern int RmRegisterResources(uint session, uint nFiles, string[] files, uint nApps, IntPtr apps, uint nServices, string[] services);
        [DllImport("rstrtmgr.dll")]
        static extern int RmGetList(uint session, out uint needed, ref uint count, [In, Out] RM_PROCESS_INFO[] info, ref uint reasons);

        /// <summary>
        /// The programs that have the file open or loaded, as "name.exe" (empty when nobody does — then a
        /// refusal to delete it is a protection, not "in use").
        /// </summary>
        public static List<string> LockedBy(string path)
        {
            var result = new List<string>();
            uint session;
            try
            {
                if (RmStartSession(out session, 0, new StringBuilder(64)) != 0) return result;
            }
            catch { return result; }
            try
            {
                if (RmRegisterResources(session, 1, new[] { path }, 0, IntPtr.Zero, 0, null) != 0) return result;
                uint needed, count = 0, reasons = 0;
                int rc = RmGetList(session, out needed, ref count, null, ref reasons);
                if (rc != 234 /* ERROR_MORE_DATA */ || needed == 0) return result;
                RM_PROCESS_INFO[] info = null;
                // Someone may open the file between the two calls: ask again with the new size.
                for (int attempt = 0; attempt < 5 && rc == 234; attempt++)
                {
                    info = new RM_PROCESS_INFO[needed + 2];
                    count = (uint)info.Length;
                    rc = RmGetList(session, out needed, ref count, info, ref reasons);
                }
                if (rc != 0) return result;
                for (int i = 0; i < count; i++)
                {
                    string name = null;
                    try
                    {
                        string img = ImagePath(info[i].Process.dwProcessId);
                        name = img != null ? Path.GetFileName(img) : info[i].strAppName;
                    }
                    catch { }
                    if (!string.IsNullOrEmpty(name) && !result.Contains(name)) result.Add(name);
                }
            }
            catch { }
            finally { RmEndSession(session); }
            return result;
        }
    }
}
