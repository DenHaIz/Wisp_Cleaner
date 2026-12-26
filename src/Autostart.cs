using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security;
using System.Security.Principal;
using System.Text;

namespace Wisp
{
    /// <summary>
    /// "Start with Windows" as a Task Scheduler task: a requireAdministrator exe in the Run key is
    /// blocked at sign-in, a task with highest privileges is not. The task points at wherever the
    /// portable exe currently is; turning the option off deletes the task and leaves nothing behind.
    /// </summary>
    static class Autostart
    {
        const string TaskName = "Wisp Cleaner";

        /// <summary>Protected copy used by the task: %ProgramFiles%\Wisp Cleaner.</summary>
        public static string InstallDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Wisp Cleaner"); }
        }

        public static string InstalledExe { get { return Path.Combine(InstallDir, "WispCleaner.exe"); } }

        public static bool RunningInstalled
        {
            get { return string.Equals(Path.GetFullPath(Settings.ExePath), Path.GetFullPath(InstalledExe), StringComparison.OrdinalIgnoreCase); }
        }

        static byte[] selfImage;

        /// <summary>
        /// Keeps this exe's bytes as they were at start. The portable exe usually sits in a folder its user can write
        /// to: copying it by path later could copy a file swapped in meanwhile into Program Files, where the task
        /// runs it with administrator rights at every sign-in.
        /// </summary>
        public static void RememberSelf()
        {
            try { if (!RunningInstalled) selfImage = File.ReadAllBytes(Settings.ExePath); }
            catch { }
        }

        /// <summary>Copies this exe (and the settings) to Program Files unless it is already running from there.</summary>
        static void Install()
        {
            if (RunningInstalled) return;
            if (selfImage == null) throw new InvalidOperationException(L.T("не удалось прочитать программу", "the program file could not be read"));
            Directory.CreateDirectory(InstallDir);
            try
            {
                if (File.Exists(InstalledExe) && File.ReadAllBytes(InstalledExe).SequenceEqual(selfImage)) { CopySettings(); return; }
                File.WriteAllBytes(InstalledExe, selfImage);
            }
            catch (IOException)
            {
                // The installed copy is running (in the tray): keep it, it is the same program.
                if (!File.Exists(InstalledExe)) throw;
            }
            CopySettings();
        }

        /// <summary>Keeps the installed copy's settings in step with this one.</summary>
        public static void CopySettings()
        {
            try
            {
                if (RunningInstalled || !Directory.Exists(InstallDir)) return;
                if (File.Exists(Settings.IniPath)) File.Copy(Settings.IniPath, Path.Combine(InstallDir, "WispCleaner.ini"), true);
            }
            catch { }
        }

        public static void Set(bool on)
        {
            if (on) Create();
            else Delete();
        }

        /// <summary>Re-points the task at this exe if it was moved; called on start when the option is on.</summary>
        public static void Refresh()
        {
            try { if (Settings.Autostart) Create(); }
            catch { }
        }

        static void Create()
        {
            Install();
            string user = TaskUser();
            string xml =
                "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\n" +
                "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\n" +
                "  <RegistrationInfo><Description>Wisp Cleaner: starts in the tray for scheduled auto-clean.</Description></RegistrationInfo>\n" +
                "  <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + SecurityElement.Escape(user) + "</UserId><Delay>PT30S</Delay></LogonTrigger></Triggers>\n" +
                "  <Principals><Principal id=\"Author\"><UserId>" + SecurityElement.Escape(user) + "</UserId>" +
                "<LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>\n" +
                "  <Settings>\n" +
                "    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\n" +
                "    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\n" +
                "    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\n" +
                "    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\n" +
                "    <Priority>5</Priority>\n" +   // (7, the default, is below normal for processor, disk and memory: the window opened from the tray stuttered)
                "  </Settings>\n" +
                "  <Actions Context=\"Author\"><Exec><Command>\"" + SecurityElement.Escape(InstalledExe) + "\"</Command><Arguments>/tray</Arguments></Exec></Actions>\n" +
                "</Task>\n";
            // In the protected folder, not in %TEMP%: there a program without administrator rights could swap the file
            // before schtasks reads it and get a task of its own that runs as administrator.
            string tmp = Path.Combine(InstallDir, "task-" + Guid.NewGuid().ToString("N") + ".xml");
            try
            {
                File.WriteAllText(tmp, xml, Encoding.Unicode);
                Schtasks("/Create /TN \"" + TaskName + "\" /XML \"" + tmp + "\" /F");
            }
            finally
            {
                try { File.Delete(tmp); } catch { }
            }
        }

        /// <summary>
        /// Whose sign-in starts the task. With Windows' administrator protection the elevated account is a hidden
        /// one that never signs in: the task is the signed-in user's then. Otherwise this app's account (the same
        /// person, or the administrator who typed their password at UAC — a standard user's task could not start an
        /// exe that needs administrator rights).
        /// </summary>
        static string TaskUser()
        {
            if (AdminProtection && !string.IsNullOrEmpty(Secure.ShellSid))
            {
                try { return new SecurityIdentifier(Secure.ShellSid).Translate(typeof(NTAccount)).Value; }
                catch { }
            }
            return WindowsIdentity.GetCurrent().Name;
        }

        /// <summary>Windows' administrator protection is on (elevation runs as a separate, system-managed account).</summary>
        public static bool AdminProtection
        {
            get
            {
                try
                {
                    using (var b = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64))
                    using (var k = b.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System"))
                    {
                        object v = k != null ? k.GetValue("TypeOfAdminApprovalMode") : null;
                        return v is int && (int)v == 2;
                    }
                }
                catch { return false; }
            }
        }

        static void Delete()
        {
            if (Exists()) Schtasks("/Delete /TN \"" + TaskName + "\" /F");
            // Remove the protected copy too, so nothing is left behind (unless it is the one running).
            if (!RunningInstalled && Directory.Exists(InstallDir))
            {
                try { Directory.Delete(InstallDir, true); } catch { }
            }
        }

        public static bool Exists()
        {
            try { return Run("/Query /TN \"" + TaskName + "\"").ExitCode == 0; }
            catch { return false; }
        }

        static void Schtasks(string args)
        {
            var r = Run(args);
            if (r.ExitCode != 0) throw new InvalidOperationException(r.Output.Trim().Length > 0 ? r.Output.Trim() : "schtasks: " + r.ExitCode);
        }

        class Result
        {
            public int ExitCode;
            public string Output;
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern int GetOEMCP();

        static Result Run(string args)
        {
            // Console tools write in the system's OEM code page (not the one of the user's format settings).
            Encoding oem;
            try { oem = Encoding.GetEncoding(GetOEMCP()); } catch { oem = Encoding.Default; }
            var psi = new ProcessStartInfo(Secure.Tool("schtasks.exe"), args)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = oem, StandardErrorEncoding = oem,
            };
            using (var p = Process.Start(psi))
            {
                // Both streams read as they come: one filling up cannot block the other, and the time limit holds.
                var sb = new StringBuilder();
                p.OutputDataReceived += (s, e) => { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
                p.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                bool exited = p.WaitForExit(15000);
                if (exited) p.WaitForExit();
                else { try { p.Kill(); } catch { } }
                lock (sb) return new Result { ExitCode = exited ? p.ExitCode : -1, Output = exited ? sb.ToString() : "schtasks: timeout" };
            }
        }
    }
}
