using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;
using Windows.Foundation;
using Windows.Management.Deployment;

namespace Wisp
{
    /// <summary>A package as Windows keeps it: for the whole PC, with everyone who has it.</summary>
    class StorePackage
    {
        public string Name = "", FullName = "", Family = "", Version = "", Location = "";
        public bool Bundle, System;
        /// <summary>Given to new accounts; null: it could not be asked.</summary>
        public bool? Provisioned;
        public DateTime? Installed;
        /// <summary>The accounts of people that have it installed.</summary>
        public readonly List<string> Users = new List<string>();
    }

    /// <summary>Windows' own reason for a refusal.</summary>
    class StoreException : Exception
    {
        public StoreException(int code, string text) : base(text) { HResult = code; }
        public int Code { get { return HResult; } }
    }

    /// <summary>
    /// Windows' package manager, asked directly (Windows.Management.Deployment). Every call to it is in this class, so that
    /// on a system without it only these methods fail to load, and StoreApps goes on with PowerShell.
    /// </summary>
    static class Appx
    {
        const PackageTypes Apps = PackageTypes.Main | PackageTypes.Bundle;
        /// <summary>RemovalOptions.RemoveForAllUsers, since Windows 10 1809.</summary>
        const RemovalOptions ForAll = (RemovalOptions)0x80000;

        /// <summary>The apps of everyone (administrators only) or of this account; families: only this one.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static List<StorePackage> Find(bool everyone, string family)
        {
            var pm = new PackageManager();
            IEnumerable<Windows.ApplicationModel.Package> all =
                everyone ? (family == null ? pm.FindPackagesWithPackageTypes(Apps) : pm.FindPackagesWithPackageTypes(family, Apps))
                         : (family == null ? pm.FindPackagesForUserWithPackageTypes("", Apps) : pm.FindPackagesForUserWithPackageTypes("", family, Apps));
            HashSet<string> provisioned = null;
            if (everyone) try { provisioned = Provisioned(pm); } catch { }
            var list = new List<StorePackage>();
            foreach (var p in all)
            {
                var s = new StorePackage();
                try
                {
                    var id = p.Id;
                    s.Name = id.Name; s.FullName = id.FullName; s.Family = id.FamilyName;
                    s.Version = id.Version.Major + "." + id.Version.Minor + "." + id.Version.Build + "." + id.Version.Revision;
                }
                catch { continue; }
                try { s.Bundle = p.IsBundle; } catch { }
                try { s.System = p.SignatureKind == Windows.ApplicationModel.PackageSignatureKind.System; } catch { }
                // (Its files are gone, or on a disk that is not connected: it is listed all the same, and can be removed.)
                try { s.Location = p.InstalledLocation.Path ?? ""; } catch { }
                try { var d = p.InstalledDate.LocalDateTime; if (d.Year > 2000) s.Installed = d; } catch { }
                if (provisioned != null) s.Provisioned = provisioned.Contains(s.Family);
                if (everyone)
                    foreach (var u in pm.FindUsers(s.FullName))
                        if (u.InstallState == PackageInstallState.Installed && StoreApps.IsPerson(u.UserSecurityId)) s.Users.Add(u.UserSecurityId);
                list.Add(s);
            }
            return list;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static HashSet<string> Provisioned(PackageManager pm)
        {
            return new HashSet<string>(pm.FindProvisionedPackages().Select(p => p.Id.FamilyName), StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>The families of every package of the PC, of any kind.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static HashSet<string> Families()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in new PackageManager().FindPackagesWithPackageTypes(Apps | PackageTypes.Framework | PackageTypes.Resource | PackageTypes.Optional)) set.Add(p.Id.FamilyName);
            return set;
        }

        /// <summary>Whether one person has the package.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static bool Has(string sid, string family)
        {
            return new PackageManager().FindPackagesForUserWithPackageTypes(sid ?? "", family, PackageTypes.Main).Any();
        }

        /// <summary>The app as one person has it: of a signed-out user often an older version than the others'.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static List<string> FullNames(string sid, string family)
        {
            return new PackageManager().FindPackagesForUserWithPackageTypes(sid ?? "", family, PackageTypes.Main).Select(p => p.Id.FullName).ToList();
        }

        /// <summary>New accounts get the app.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static bool IsProvisioned(string family) { return Provisioned(new PackageManager()).Contains(family); }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Remove(string fullName, bool everyone, Action<int> progress, Action waiting, Func<bool> cancel)
        {
            var pm = new PackageManager();
            Finish(everyone ? pm.RemovePackageAsync(fullName, ForAll) : pm.RemovePackageAsync(fullName), progress, waiting, cancel);
        }

        /// <summary>New accounts do not get it any more, nor does the next big update bring it back.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Deprovision(string family)
        {
            Finish(new PackageManager().DeprovisionPackageForAllUsersAsync(family), null, null, null);
        }

        static void Finish(IAsyncOperationWithProgress<DeploymentResult, DeploymentProgress> op, Action<int> progress, Action waiting, Func<bool> cancel)
        {
            // (Not disposed of: Windows may still answer after the wait was given up.)
            var done = new ManualResetEvent(false);
            if (progress != null) op.Progress = (o, p) => progress((int)p.percentage);
            op.Completed = (o, s) => done.Set();
            var end = DateTime.UtcNow.AddMinutes(10);
            for (int i = 1; !done.WaitOne(300) && DateTime.UtcNow < end; i++)
            {
                if (cancel != null && cancel()) throw new OperationCanceledException();   // (Windows goes on by itself)
                if (i % 10 == 0 && waiting != null) waiting();
            }
            if (!done.WaitOne(0))
                throw new TimeoutException(L.T("Windows не закончила удаление за 10 минут", "Windows did not finish the removal within 10 minutes"));
            if (op.Status == AsyncStatus.Completed) return;
            string text = "";
            try { text = op.GetResults().ErrorText; } catch { }
            var why = op.ErrorCode;
            throw new StoreException(why != null ? why.HResult : 0, string.IsNullOrWhiteSpace(text) ? why != null ? why.Message : "" : text);
        }
    }

    /// <summary>
    /// Microsoft Store (packaged) apps. As administrator one row stands for an app on the whole PC: Windows keeps its files
    /// once, registers them for each person, and holds a copy ready for new accounts ("provisioned"). An app removed for one
    /// person only stays on the disk and comes back with the next account or big update, so the usual removal is for everyone.
    /// </summary>
    static class StoreApps
    {
        /// <summary>Tests: go the PowerShell way.</summary>
        internal static bool NoApi;

        internal static bool IsPerson(string sid) { return sid != null && (sid.StartsWith("S-1-5-21-") || sid.StartsWith("S-1-12-1-")); }

        /// <summary>Asks Windows directly, or PowerShell where that is not possible.</summary>
        static T Ask<T>(Func<T> direct, Func<T> shell)
        {
            if (NoApi) return shell();
            try { return direct(); }
            catch (StoreException) { throw; }
            catch (TimeoutException) { throw; }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { return shell(); }
        }

        public static List<InstalledApp> Load()
        {
            bool everyone = Secure.IsElevated;
            var all = Ask(() => Appx.Find(everyone, null), () => FindShell(everyone, null));
            // (Windows 10 before 2004 and Server 2019 list the apps, but tell only PowerShell which of them new accounts get.)
            if (everyone && all.Count > 0 && all.All(p => p.Provisioned == null)) GivenByShell(all);
            var list = new List<InstalledApp>();
            // A family may be there in several versions (one waits for a user to sign in): the newest one people have stands for it.
            foreach (var family in all.Where(p => !p.Bundle && !p.System).GroupBy(p => p.Family, StringComparer.OrdinalIgnoreCase))
            {
                var p = family.OrderByDescending(x => x.Users.Count > 0).ThenByDescending(x => VersionOf(x.Version)).First();
                var app = new InstalledApp
                {
                    Kind = AppKind.Store, Name = p.Name, PackageFullName = p.FullName, PackageFamilyName = p.Family, InstallLocation = p.Location,
                    Version = p.Version, Everyone = everyone, InstallDate = p.Installed, Provisioned = family.First().Provisioned,
                    Users = family.SelectMany(x => x.Users).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                };
                // (Without a readable manifest it is listed by its own name: such a damaged app needs removing most.)
                ReadManifest(app);
                if (everyone && app.Users.Count == 0) app.Hidden = true;
                list.Add(app);
            }
            return list;
        }

        static Version VersionOf(string s) { Version v; return System.Version.TryParse(s, out v) ? v : new Version(0, 0); }

        /// <summary>The families of every package on this PC; null when it cannot be told.</summary>
        public static HashSet<string> Families()
        {
            if (!Secure.IsElevated) return null;
            try { var f = Appx.Families(); return f.Count > 10 ? f : null; }
            catch { return null; }
        }

        /// <summary>Whether the app is still there; null when it could not be asked — that must never read as "gone".</summary>
        public static bool? IsInstalled(InstalledApp app)
        {
            try
            {
                if (app.UserSid != null || !app.Everyone)
                    return Ask(() => Appx.Has(app.UserSid, app.PackageFamilyName), () => HasShell(app.UserSid, app.PackageFamilyName));
                var left = Ask(() => Appx.Find(true, app.PackageFamilyName), () => FindShell(true, app.PackageFamilyName));
                return app.Users.Count == 0 ? left.Count > 0 : left.Any(p => p.Users.Count > 0);
            }
            catch { return null; }
        }

        /// <summary>
        /// Ends what runs from the app's folder. Windows closes the app itself, but only what it started as this app: for a
        /// helper started in another way (a service, an update, a script) it waits without end.
        /// </summary>
        /// <param name="onlyOf">Only what this account runs: the others keep the app, and may be working in it.</param>
        static void Close(IEnumerable<string> folders, string onlyOf = null)
        {
            var dirs = folders.Where(f => !string.IsNullOrEmpty(f) && Drives.IsLocal(f) && f.IndexOf(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) > 0).Select(FileOps.Norm).ToList();
            if (dirs.Count == 0) return;
            try { LeftoverRemover.KillProcessesUnder(dirs, onlyOf); } catch { }
        }

        /// <summary>
        /// Removes the app; throws with Windows' reason, in plain words, when it is still there afterwards, and
        /// OperationCanceledException when cancel() ended the wait (Windows may still finish it). Returns what is to be said though
        /// the app went, or null.
        /// </summary>
        public static string Uninstall(InstalledApp app, Action<int> progress, Func<bool> cancel = null)
        {
            Exception why = null, back = null;
            if (app.UserSid != null || !app.Everyone)
            {
                bool own = app.UserSid == null || string.Equals(app.UserSid, Secure.SelfSid, StringComparison.OrdinalIgnoreCase);
                string whose = app.OthersHaveIt ? app.UserSid : null;
                for (int i = 0; i < 2; i++)
                {
                    var dirs = new List<string> { app.InstallLocation };
                    Action close = () => Close(dirs, whose);
                    try
                    {
                        var names = Ask(() => Appx.FullNames(app.UserSid, app.PackageFamilyName), () => NamesShell(app.UserSid, app.PackageFamilyName));
                        // (An older version lies in a folder of its own beside the newer one.)
                        string home = string.IsNullOrEmpty(app.InstallLocation) ? null : Path.GetDirectoryName(app.InstallLocation.TrimEnd('\\'));
                        if (home != null) dirs.AddRange(names.Select(n => Path.Combine(home, n)));
                        foreach (string name in names)
                        {
                            string full = name;
                            // (For somebody else: only the command knows how to.)
                            if (own) Ask(() => { Appx.Remove(full, false, progress, close, cancel); return 0; }, () => { RemoveShell(full, null, cancel); return 0; });
                            else RemoveShell(full, app.UserSid, cancel);
                        }
                        why = null;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { why = ex; }
                    if (why == null || !InUse(why)) break;
                    close();
                }
            }
            else why = RemoveForEveryone(app, progress, cancel, out back);

            bool? still = IsInstalled(app);
            if (still == false)
            {
                bool? given = app.Everyone && app.UserSid == null && app.Provisioned != false ? IsProvisioned(app.PackageFamilyName) : false;
                return given == false ? null
                    : given == null && back == null ? L.T("но не удалось проверить, выдаёт ли его Windows новым пользователям", "but it could not be checked whether Windows gives it to new users")
                    : L.T("но Windows по-прежнему выдаёт его новым пользователям", "but Windows still gives it to new users") + (back != null ? ": " + Explain(back) : "");
            }
            if (why != null) throw new InvalidOperationException(Explain(why));
            throw new InvalidOperationException(still == null
                ? L.T("не удалось проверить, удалилось ли приложение", "could not check whether the app is gone")
                : L.T("Windows сообщила об успехе, но приложение осталось", "Windows reported success, but the app is still there"));
        }

        /// <summary>null: it could not be asked.</summary>
        static bool? IsProvisioned(string family)
        {
            try { return Ask(() => Appx.IsProvisioned(family), () => ProvisionedShell().Contains(family)); }
            catch { return null; }
        }

        /// <param name="back">Why Windows still gives the app to new accounts, or null.</param>
        static Exception RemoveForEveryone(InstalledApp app, Action<int> progress, Func<bool> cancel, out Exception back)
        {
            Exception why = null;
            back = null;
            string family = app.PackageFamilyName;
            // First of all it stops being given to new accounts: else it could be put back while it is being removed.
            if (app.Provisioned != false)
                try { Ask(() => { Appx.Deprovision(family); return 0; }, () => { DeprovisionShell(app.Name, family); return 0; }); }
                catch (Exception ex) { back = ex; }
            for (int round = 0; round < 3; round++)
            {
                List<StorePackage> left;
                try { left = Ask(() => Appx.Find(true, family), () => FindShell(true, family)); }
                catch (Exception ex) { return ex; }
                if (left.Count == 0) return null;
                why = null;
                Action close = () => Close(left.Select(p => p.Location));
                close();
                // A bundle first (its parts go with it), then every version that is left.
                foreach (var p in left.OrderByDescending(x => x.Bundle))
                {
                    if (cancel != null && cancel()) throw new OperationCanceledException();
                    try { Ask(() => { Appx.Remove(p.FullName, true, progress, close, cancel); return 0; }, () => { RemoveShell(p.FullName, "*", cancel); return 0; }); }
                    catch (OperationCanceledException) { throw; }
                    catch (TimeoutException ex) { return ex; }   // (one wait of ten minutes is enough)
                    catch (Exception ex) { if (why == null || Code(why) == NotFound) why = ex; }
                }
            }
            // Refused for all at once: person by person.
            try
            {
                foreach (var p in Ask(() => Appx.Find(true, family), () => FindShell(true, family)).Where(x => !x.Bundle))
                    foreach (string sid in p.Users)
                    {
                        if (cancel != null && cancel()) throw new OperationCanceledException();
                        try { RemoveShell(p.FullName, sid, cancel); }
                        catch (OperationCanceledException) { throw; }
                        catch (TimeoutException) { throw; }
                        catch (Exception ex) { why = ex; }
                    }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { why = ex; }
            return why;
        }

        // ---------- refusals ----------

        const int NotFound = unchecked((int)0x80073CF1);

        static int Code(Exception ex)
        {
            var s = ex as StoreException;
            return s != null ? s.Code : 0;
        }

        static bool InUse(Exception ex) { int c = Code(ex); return c == unchecked((int)0x80073D02) || c == unchecked((int)0x80073D00) || c == unchecked((int)0x80070020); }

        /// <summary>What the refusal means and what can be done; Windows' own words where nothing better is known.</summary>
        internal static string Explain(Exception ex)
        {
            int code = Code(ex);
            string say = null;
            switch (unchecked((uint)code))
            {
                case 0x80070032: case 0x80073CFA:
                    say = L.T("Windows не разрешает удалить это приложение: оно часть системы или закреплено организацией", "Windows does not allow removing this app: it is part of the system or kept by the organization"); break;
                case 0x80073D02: case 0x80073D00: case 0x80070020:
                    say = L.T("приложение занято: закройте его и повторите", "the app is in use: close it and try again"); break;
                case 0x80073D19:
                    say = L.T("пользователь вышел из системы во время удаления — повторите", "the user signed out during the removal — try again"); break;
                case 0x80073CF1:
                    say = L.T("Windows уже не находит это приложение", "Windows does not find this app any more"); break;
                case 0x80073CF3:
                    say = L.T("приложение нужно другому установленному приложению", "another installed app needs it"); break;
                case 0x80073CF6: case 0x80073CF7:
                    say = L.T("Windows не смогла снять приложение с учёта — перезагрузите ПК и повторите", "Windows could not unregister the app — restart the PC and try again"); break;
                case 0x80073CFD: case 0x80073D0B: case 0x80070003:
                    say = L.T("нет диска, на который приложение установлено, — подключите его", "the drive the app is installed on is missing — connect it"); break;
                case 0x80070422:
                    say = L.T("служба развёртывания AppX отключена — включите её (AppXSvc)", "the AppX deployment service is disabled — enable it (AppXSvc)"); break;
                case 0x80070005:
                    say = L.T("нет доступа: запустите Wisp Cleaner от администратора", "access denied: run Wisp Cleaner as administrator"); break;
            }
            string own = Regex.Replace(ex.Message ?? "", @"\s+", " ").Trim();
            if (say == null) say = own.Length > 200 ? own.Substring(0, 200) + "…" : own;
            return say + (code != 0 ? " (0x" + code.ToString("X8") + ")" : "");
        }

        // ---------- PowerShell ----------

        static string Q(string s) { return "'" + (s ?? "").Replace("'", "''") + "'"; }

        /// <summary>The same as Appx.Find, told by Get-AppxPackage.</summary>
        static List<StorePackage> FindShell(bool everyone, string family)
        {
            string output = PowerShell(
                "$ErrorActionPreference='Stop'; try { Get-AppxPackage" + (everyone ? " -AllUsers" : "") + " -PackageTypeFilter Main,Bundle" +
                " | Where-Object { " + (family == null ? "$true" : "$_.PackageFamilyName -eq " + Q(family)) + " } | ForEach-Object { " +
                "$u = ''; " + (everyone ? "$u = (@($_.PackageUserInformation | Where-Object { \"$($_.InstallState)\" -like 'Installed*' } | ForEach-Object { $_.UserSecurityId.Sid }) -join ','); " : "") +
                "'pkg' + \"`t\" + $_.Name + \"`t\" + $_.PackageFullName + \"`t\" + $_.PackageFamilyName + \"`t\" + $_.InstallLocation + \"`t\" + $_.Version + \"`t\" + $_.IsBundle + \"`t\" + ($_.SignatureKind -eq 'System' -or $_.NonRemovable) + \"`t\" + $u }; 'done' } catch { 'err ' + $_.Exception.Message }", 120000);
            if (LastLine(output) != "done") throw new InvalidOperationException(LastLine(output).Length > 4 ? LastLine(output).Substring(4) : "PowerShell");
            var list = new List<StorePackage>();
            foreach (string line in output.Split('\n'))
            {
                var f = line.TrimEnd('\r').Split('\t');
                if (f.Length < 9 || f[0] != "pkg") continue;
                var p = new StorePackage { Name = f[1], FullName = f[2], Family = f[3], Location = f[4], Version = f[5], Bundle = f[6] == "True", System = f[7] == "True" };
                p.Users.AddRange(f[8].Split(',').Where(IsPerson));
                list.Add(p);
            }
            return list;
        }

        static void GivenByShell(List<StorePackage> all)
        {
            try
            {
                var given = ProvisionedShell();
                foreach (var p in all) p.Provisioned = given.Contains(p.Family);
            }
            catch (InvalidOperationException) { }
            catch (TimeoutException) { }
        }

        /// <summary>The families given to new accounts, told by Get-AppxProvisionedPackage.</summary>
        static HashSet<string> ProvisionedShell()
        {
            string output = PowerShell("try { Get-AppxProvisionedPackage -Online -ErrorAction Stop | ForEach-Object { 'pkg' + \"`t\" + $_.DisplayName + \"`t\" + $_.PackageName }; 'done' } catch { 'err ' + $_.Exception.Message }", 120000);
            if (LastLine(output) != "done") throw new InvalidOperationException(LastLine(output));
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string line in output.Split('\n'))
            {
                var f = line.TrimEnd('\r').Split('\t');
                if (f.Length == 3 && f[0] == "pkg") set.Add(f[1] + f[2].Substring(Math.Max(0, f[2].LastIndexOf('_'))));
            }
            return set;
        }

        static List<string> NamesShell(string sid, string family)
        {
            string output = PowerShell("try { Get-AppxPackage" + UserArg(sid) + " -ErrorAction Stop | Where-Object { $_.PackageFamilyName -eq " + Q(family) +
                " } | ForEach-Object { 'pkg' + \"`t\" + $_.PackageFullName }; 'done' } catch { 'err ' + $_.Exception.Message }", 60000);
            if (LastLine(output) != "done") throw new InvalidOperationException(LastLine(output));
            return output.Split('\n').Select(l => l.TrimEnd('\r').Split('\t')).Where(f => f.Length == 2 && f[0] == "pkg").Select(f => f[1]).ToList();
        }

        static bool HasShell(string sid, string family)
        {
            string last = LastLine(PowerShell("try { $p = @(Get-AppxPackage" + UserArg(sid) + " -ErrorAction Stop | Where-Object { $_.PackageFamilyName -eq " + Q(family) +
                " }); if ($p.Count -gt 0) { 'yes' } else { 'no' } } catch { 'err ' + $_.Exception.Message }", 60000));
            if (last == "yes") return true;
            if (last == "no") return false;
            throw new InvalidOperationException(last);
        }

        /// <summary>sid: null for this account, "*" for everyone.</summary>
        static void RemoveShell(string fullName, string sid, Func<bool> cancel)
        {
            string last = LastLine(PowerShell("try { Remove-AppxPackage -Package " + Q(fullName) + (sid == "*" ? " -AllUsers" : UserArg(sid)) +
                " -ErrorAction Stop; 'ok' } catch { 'err ' + ('{0:X8}' -f $_.Exception.HResult) + ' ' + ($_.Exception.Message -replace '\\s+', ' ') }", 10 * 60000, cancel));
            if (last == "ok") return;
            // The code of the refusal itself stands in the text ("HRESULT: 0x80073CFA").
            var m = Regex.Match(last, @"0x([0-9A-F]{8})", RegexOptions.IgnoreCase);
            throw new StoreException(m.Success ? unchecked((int)Convert.ToUInt32(m.Groups[1].Value, 16)) : 0, last.StartsWith("err ") && last.Length > 13 ? last.Substring(13) : "PowerShell " + last);
        }

        static void DeprovisionShell(string name, string family)
        {
            string id = family.Substring(family.LastIndexOf('_') + 1), stem = family.Substring(0, Math.Max(0, family.LastIndexOf('_')));
            string last = LastLine(PowerShell("try { Get-AppxProvisionedPackage -Online | Where-Object { $_.DisplayName -eq " + Q(stem) + " -and $_.PackageName -like " + Q("*_" + id) +
                " } | ForEach-Object { Remove-AppxProvisionedPackage -Online -AllUsers -PackageName $_.PackageName -ErrorAction Stop | Out-Null }; 'ok' } catch { 'err ' + $_.Exception.Message }", 5 * 60000));
            if (last != "ok") throw new StoreException(0, last.StartsWith("err ") ? last.Substring(4) : "PowerShell");
        }

        /// <summary>" -User 'S-1-5-…'" for another user's packages (administrator only), empty for this account's.</summary>
        static string UserArg(string sid)
        {
            return sid == null || !Regex.IsMatch(sid, @"^S-1-[0-9\-]+$") ? "" : " -User '" + sid + "'";
        }

        // ---------- names and pictures ----------

        /// <summary>Display name, publisher and logo from AppxManifest.xml; Hidden: it has no Start menu entry. False when it cannot be read.</summary>
        static bool ReadManifest(InstalledApp app)
        {
            string path = Path.Combine(app.InstallLocation, "AppxManifest.xml");
            if (!Drives.HasFile(path)) return false;
            try
            {
                // (Of an app installed from a folder the person can write the file: nothing outside it is read for it.)
                var doc = new XmlDocument { XmlResolver = null };
                using (var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null })) doc.Load(reader);
                string display = null, publisher = null, logo = null;
                bool listed = false;
                foreach (XmlNode n in doc.GetElementsByTagName("*"))
                {
                    if (n.LocalName == "DisplayName" && n.ParentNode != null && n.ParentNode.LocalName == "Properties") display = n.InnerText;
                    else if (n.LocalName == "PublisherDisplayName") publisher = n.InnerText;
                    else if (n.LocalName == "Logo" && n.ParentNode != null && n.ParentNode.LocalName == "Properties") logo = n.InnerText;
                    else if (n.LocalName == "VisualElements")
                    {
                        var attr = n.Attributes != null ? n.Attributes["AppListEntry"] : null;
                        if (attr == null || !attr.Value.Equals("none", StringComparison.OrdinalIgnoreCase)) listed = true;
                    }
                }
                app.Hidden = !listed;
                app.Name = Resolve(app, display) ?? app.Name;
                app.Publisher = Resolve(app, publisher) ?? "";
                if (logo != null) app.Icon = FindLogo(Path.Combine(app.InstallLocation, logo));
                return true;
            }
            catch { return false; }
        }

        static string Resolve(InstalledApp app, string value)
        {
            if (string.IsNullOrEmpty(value)) return null;
            if (!value.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)) return value;
            string key = value.Substring("ms-resource:".Length);
            var candidates = new List<string>();
            if (key.StartsWith("//")) candidates.Add("ms-resource:" + key);
            else if (key.StartsWith("/")) candidates.Add("ms-resource://" + app.Name + key);
            else
            {
                candidates.Add("ms-resource://" + app.Name + "/resources/" + key);
                candidates.Add("ms-resource://" + app.Name + "/" + key);
            }
            foreach (string c in candidates)
            {
                string r = Native.LoadIndirectString("@{" + app.PackageFullName + "?" + c + "}");
                if (!string.IsNullOrEmpty(r)) return r;
            }
            return null;
        }

        /// <summary>Logo files carry scale qualifiers (StoreLogo.scale-100.png): pick the best existing one.</summary>
        static string FindLogo(string declared)
        {
            if (Drives.HasFile(declared)) return declared;
            string dir = Path.GetDirectoryName(declared);
            if (!Drives.HasDir(dir)) return null;
            string stem = Path.GetFileNameWithoutExtension(declared), ext = Path.GetExtension(declared);
            string[] files;
            try { files = Directory.GetFiles(dir, stem + "*" + ext); }
            catch { return null; }
            foreach (string pref in new[] { "targetsize-32", "scale-200", "scale-100", "targetsize-48", "targetsize-24" })
            {
                var f = files.FirstOrDefault(x => x.IndexOf(pref, StringComparison.OrdinalIgnoreCase) >= 0 && x.IndexOf("contrast", StringComparison.OrdinalIgnoreCase) < 0);
                if (f != null) return f;
            }
            return files.FirstOrDefault();
        }

        public static System.Drawing.Bitmap LoadLogo(string path)
        {
            try
            {
                using (var src = System.Drawing.Image.FromFile(path))
                {
                    var bmp = new System.Drawing.Bitmap(32, 32);
                    using (var g = System.Drawing.Graphics.FromImage(bmp))
                    {
                        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                        g.DrawImage(src, 0, 0, 32, 32);
                    }
                    return bmp;
                }
            }
            catch { return null; }
        }

        static string LastLine(string output)
        {
            var lines = (output ?? "").Split('\n').Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
            return lines.Count > 0 ? lines[lines.Count - 1] : "";
        }

        static string PowerShell(string script, int timeoutMs, Func<bool> cancel = null)
        {
            script = "[Console]::OutputEncoding=[Text.Encoding]::UTF8;" + script;
            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            var psi = new ProcessStartInfo(Secure.Tool("powershell.exe"), "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + encoded)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
            };
            using (var p = Process.Start(psi))
            {
                // Read as it comes, so the time limit holds even if PowerShell (or AppX) hangs.
                var sb = new StringBuilder();
                p.OutputDataReceived += (s, e) => { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
                p.ErrorDataReceived += (s, e) => { };
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                bool ended = false, stop = false;
                for (var sw = Stopwatch.StartNew(); !(ended = p.WaitForExit(300)) && !stop && sw.ElapsedMilliseconds < timeoutMs; ) stop = cancel != null && cancel();
                if (ended) p.WaitForExit();
                else
                {
                    try { p.Kill(); } catch { }
                    if (stop) throw new OperationCanceledException();
                    throw new TimeoutException(L.T("PowerShell не ответил вовремя", "PowerShell did not answer in time"));
                }
                lock (sb) return sb.ToString();
            }
        }
    }
}
