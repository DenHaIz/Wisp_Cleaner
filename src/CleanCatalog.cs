using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Wisp
{
    /// <summary>WindowsOld and ComponentStore are links: Windows removes those itself, the cleaning never touches them.</summary>
    enum Special { None, RecycleBin, WindowsOld, ComponentStore }

    /// <summary>One thing the cleaner can remove, e.g. "temporary files" or "Discord cache".</summary>
    class CleanItem
    {
        public string Id, Ru, En, NoteRu, NoteEn;
        public bool DefaultOn = true, Risky;
        public Func<IEnumerable<string>> Roots;
        public string[] Patterns;
        public bool Recursive = true;
        public int MinAgeHours;
        public Special Special;
        /// <summary>Its program runs now: the files are in use, and half of a cache is worse than all of it. Asked again right before deleting.</summary>
        public Func<bool> Busy;
        /// <summary>The drive it is looked for on ("D:\\"); empty: every disk of this PC.</summary>
        public string Drive = "";
        /// <summary>Finds its files in a way of its own (they still have to lie in one of the roots).</summary>
        public Action<List<FileEntry>, Func<bool>> Gather;
        /// <summary>After the cleaning: what is left to tidy up.</summary>
        public Action After;
        /// <summary>What Busy said at the last scan.</summary>
        public volatile bool BusyNow;

        /// <summary>A link row: never ticked, never cleaned.</summary>
        public bool Link { get { return Special == Special.WindowsOld || Special == Special.ComponentStore; } }

        public bool IsBusy()
        {
            try { return Busy != null && Busy(); }
            catch { return false; }
        }

        // results of the last scan
        public long Size;
        public long Count;
        public bool Scanned;
        public List<FileEntry> Files = new List<FileEntry>();

        public string Name { get { return L.T(Ru, En); } }
        public string Note { get { return L.T(NoteRu, NoteEn); } }

        public bool Checked
        {
            // Read by the scan and auto-clean threads while the UI changes it.
            get
            {
                bool v;
                if (Link) return false;
                lock (Settings.Items) return Settings.Items.TryGetValue(Id, out v) ? v : DefaultOn;
            }
            set
            {
                lock (Settings.Items)
                {
                    if (value == DefaultOn) Settings.Items.Remove(Id);
                    else Settings.Items[Id] = value;
                }
            }
        }

        /// <summary>The folders above a path, all as FileOps.Norm writes them.</summary>
        public static IEnumerable<string> Above(string norm)
        {
            for (int i = norm.TrimEnd('\\').LastIndexOf('\\'); i > 1; i = norm.LastIndexOf('\\', i - 1)) yield return norm.Substring(0, i + 1);
        }

        /// <summary>The roots present on this PC; one lying inside another is dropped, so no file is counted twice.</summary>
        public IEnumerable<string> ExistingRoots()
        {
            if (Roots == null) return new string[0];
            // (Store apps alone make hundreds of them for every user: compared by their names once, not each with each.)
            var found = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string r in Roots())
            {
                // Never on a server: not even asked whether it is there.
                if (string.IsNullOrEmpty(r) || !Drives.IsLocal(r)) continue;
                bool exists;
                try { exists = Directory.Exists(r) || File.Exists(r); } catch { exists = false; }
                string norm = FileOps.Norm(r);
                if (exists && !found.ContainsKey(norm) && Drives.Holds(Drive, r)) found.Add(norm, r);
            }
            return found.Where(kv => !Above(kv.Key).Any(found.ContainsKey)).Select(kv => kv.Value).ToList();
        }
    }

    class CleanGroup
    {
        public string Id, Ru, En, DescRu, DescEn, Glyph;
        public readonly List<CleanItem> Items = new List<CleanItem>();
        public string Name { get { return L.T(Ru, En); } }
        public string Desc { get { return L.T(DescRu, DescEn); } }
    }

    /// <summary>The list of everything the one-button clean knows about. Only targets present on this PC are listed.</summary>
    static class CleanCatalog
    {
        static string ProgData { get { return Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData); } }
        static string Win { get { return Environment.GetFolderPath(Environment.SpecialFolder.Windows); } }

        static Func<IEnumerable<string>> P(params string[] paths) { return () => paths; }

        /// <summary>One of these programs runs (whoever started it).</summary>
        static Func<bool> Runs(params string[] names)
        {
            return () =>
            {
                foreach (string n in names)
                {
                    var procs = System.Diagnostics.Process.GetProcessesByName(n);
                    foreach (var p in procs) p.Dispose();
                    if (procs.Length > 0) return true;
                }
                return false;
            };
        }

        /// <summary>The system drive ("C:\").</summary>
        public static string SystemDrive { get { return Path.GetPathRoot(Win); } }

        /// <summary>The drive the list is being made for.</summary>
        [ThreadStatic] static string at;

        /// <summary>The subfolders of a folder except the named ones.</summary>
        static IEnumerable<string> SubFolders(string dir, params string[] except)
        {
            try
            {
                if (!Directory.Exists(dir)) return new string[0];
                // (Links lead to a folder that is listed itself: Content.IE5 is INetCache\IE.)
                return Directory.GetDirectories(dir).Where(d => (File.GetAttributes(d) & FileAttributes.ReparsePoint) == 0 && !except.Any(x => string.Equals(Path.GetFileName(d), x, StringComparison.OrdinalIgnoreCase))).ToList();
            }
            catch { return new string[0]; }
        }

        /// <summary>Windows is installing updates (the Modules Installer runs) or waits for a restart to finish them.
        /// (Measuring the component store sets RebootPending as well, for as long as it runs: it says nothing by itself.)</summary>
        static bool UpdateBusy()
        {
            try
            {
                using (var b = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64))
                {
                    foreach (string k in new[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired",
                                                 @"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending" })
                        using (var key = b.OpenSubKey(k)) if (key != null) return true;
                }
                var procs = System.Diagnostics.Process.GetProcessesByName("TiWorker");
                foreach (var p in procs) p.Dispose();
                return procs.Length > 0;
            }
            catch { return true; }
        }

        /// <summary>drive: "D:\\", or "" for every disk of this PC; not given: the one the person chose.</summary>
        public static List<CleanGroup> Build(string drive = null)
        {
            if (drive == null) drive = Drives.Chosen;
            at = drive;
            bool system = drive.Length == 0 || drive.Equals(SystemDrive, StringComparison.OrdinalIgnoreCase);
            var groups = new List<CleanGroup>();

            var sys = Group(groups, "sys", "Система", "System", "Временные файлы Windows и программ", "Temporary files of Windows and programs", "@windows");
            Add(sys, new CleanItem
            {
                Id = "sys.temp", Ru = UserProfiles.Many ? "Временные файлы пользователей" : "Временные файлы пользователя",
                En = UserProfiles.Many ? "Users' temporary files" : "User temporary files",
                NoteRu = UserProfiles.Many ? "%TEMP% всех пользователей (" + UserProfiles.All.Count + "), старше суток" : "%TEMP%, старше суток",
                NoteEn = UserProfiles.Many ? "%TEMP% of all users (" + UserProfiles.All.Count + "), older than a day" : "%TEMP%, older than a day",
                Roots = UserTemp, MinAgeHours = 24,
            });
            Add(sys, new CleanItem
            {
                Id = "sys.wintemp", Ru = "Временные файлы Windows", En = "Windows temporary files",
                NoteRu = "Windows, её службы и системные программы; старше суток", NoteEn = "Windows, its services and system programs; older than a day",
                // (SystemTemp: the Temp of the system itself since Windows 11.)
                Roots = () => new[] { Path.Combine(Win, "Temp"), Path.Combine(Win, "SystemTemp") }.Concat(UserProfiles.ServiceLocals().Select(d => Path.Combine(d, "Temp"))), MinAgeHours = 24,
            });
            Add(sys, new CleanItem
            {
                Id = "sys.storetemp", Ru = "Временные файлы приложений Store", En = "Temporary files of Store apps",
                NoteRu = "Старше недели; данные приложений остаются", NoteEn = "Older than a week; the apps' data stays",
                // The three folders Windows itself declares temporary in every app's place.
                Roots = () => Packages().SelectMany(p => new[] { Path.Combine(p, "TempState"), Path.Combine(p, @"AC\Temp"), Path.Combine(p, @"AC\INetCache") }), MinAgeHours = 24 * 7,
            });
            Add(sys, new CleanItem
            {
                Id = "sys.inetcache", Ru = "Кэш интернета Windows", En = "Windows internet cache",
                NoteRu = "INetCache", NoteEn = "INetCache",
                // Content.Outlook holds the copies of attachments opened from Outlook (edits to them live there).
                Roots = () => UserProfiles.All.SelectMany(p => SubFolders(Path.Combine(p.Local, @"Microsoft\Windows\INetCache"), "Content.Outlook")),
            });
            Add(sys, new CleanItem
            {
                Id = "sys.thumbs", Ru = "Кэш эскизов", En = "Thumbnail cache",
                NoteRu = "Пересоздаётся проводником", NoteEn = "Rebuilt by Explorer",
                Roots = UserProfiles.Local(@"Microsoft\Windows\Explorer"), Patterns = new[] { "thumbcache_*.db" }, Recursive = false,
            });

            var upd = Group(groups, "upd", "Обновления Windows", "Windows Update", "Уже установленные загрузки обновлений", "Downloads of already installed updates", "@refresh");
            Add(upd, new CleanItem
            {
                Id = "upd.download", Ru = "Загрузки Центра обновления", En = "Windows Update downloads",
                NoteRu = @"SoftwareDistribution\Download", NoteEn = @"SoftwareDistribution\Download",
                // Not while Windows is installing updates or waits for a restart to finish them; fresh downloads stay.
                Roots = () => UpdateBusy() ? new string[0] : new[] { Path.Combine(Win, @"SoftwareDistribution\Download") },
                MinAgeHours = 24,
            });
            Add(upd, new CleanItem
            {
                Id = "upd.do", Ru = "Кэш оптимизации доставки", En = "Delivery Optimization cache",
                NoteRu = "Файлы обновлений для раздачи", NoteEn = "Update files shared with other PCs",
                Roots = P(Path.Combine(Win, @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache"),
                          Path.Combine(Win, @"SoftwareDistribution\DeliveryOptimization")),
            });

            Add(sys, new CleanItem
            {
                Id = "sys.storegone", Ru = "Данные удалённых приложений Store", En = "Data of removed Store apps", DefaultOn = false, Risky = true,
                NoteRu = "Папки приложений, которых нет ни у кого на этом ПК", NoteEn = "Folders of apps nobody on this PC has",
                Roots = GoneStoreApps,
            });
            string old = Path.Combine(SystemDrive, "Windows.old");
            if (system && Directory.Exists(old))
                upd.Items.Add(new CleanItem
                {
                    Id = "upd.old", Ru = "Предыдущая версия Windows", En = "Previous version of Windows", Special = Special.WindowsOld,
                    NoteRu = "Windows.old — удаляется в параметрах Windows", NoteEn = "Windows.old — removed in Windows settings",
                    Roots = P(old),
                });
            if (system) upd.Items.Add(new CleanItem
            {
                Id = "upd.winsxs", Ru = "Хранилище компонентов (WinSxS)", En = "Component store (WinSxS)", Special = Special.ComponentStore,
                NoteRu = "Старые версии обновлений убирает сама Windows (DISM)", NoteEn = "Windows itself removes old versions of updates (DISM)",
            });

            var bin = Group(groups, "bin", "Корзина", "Recycle Bin", drive.Length == 0 ? "Удалённые файлы на всех дисках" : "Удалённые файлы на диске " + drive.Substring(0, 2),
                drive.Length == 0 ? "Deleted files on all drives" : "Deleted files on drive " + drive.Substring(0, 2), "@trash");
            bin.Items.Add(new CleanItem
            {
                Id = "bin.recycle", Ru = "Корзина", En = "Recycle Bin", NoteRu = "Восстановить будет нельзя", NoteEn = "Cannot be restored afterwards",
                Special = Special.RecycleBin, Drive = drive,
                Roots = () => RecycleBins.OfShell(drive), Gather = (into, cancel) => RecycleBins.Collect(RecycleBins.OfShell(drive), 0, into, cancel),
                After = () => RecycleBins.Sweep(RecycleBins.OfShell(drive), 0),
            });
            Add(bin, new CleanItem
            {
                Id = "bin.others", Ru = "Корзины других пользователей", En = "Other users' Recycle Bins", DefaultOn = false, Risky = true, Recursive = false,
                NoteRu = "Удалённое больше 30 дней назад, и учётных записей, которых уже нет", NoteEn = "Deleted more than 30 days ago, and those of accounts that are gone",
                Roots = () => RecycleBins.OfOthers(drive), Gather = (into, cancel) => RecycleBins.Collect(RecycleBins.OfOthers(drive), 30, into, cancel),
                After = () => RecycleBins.Sweep(RecycleBins.OfOthers(drive), 30),
            });

            var br = Group(groups, "br", "Браузеры", "Browsers", "Только кэш: пароли и история останутся", "Cache only: passwords and history stay", "@globe");
            foreach (var b in Browsers.Detect())
            {
                var browser = b;
                Add(br, new CleanItem
                {
                    Id = "br." + b.Id, Ru = "Кэш " + b.Name, En = b.Name + " cache",
                    NoteRu = b.Profiles.Count > 1 ? "Профилей: " + b.Profiles.Count : "", NoteEn = b.Profiles.Count > 1 ? "Profiles: " + b.Profiles.Count : "",
                    // Not while the browser runs: its cache index would no longer match the files.
                    Busy = () => browser.IsRunning,
                    Roots = () => browser.Profiles.SelectMany(p => p.Paths(BrowserData.Cache)),
                });
            }

            var apps = Group(groups, "app", "Приложения", "Apps", "Кэш мессенджеров, плееров и лаунчеров", "Cache of messengers, players and launchers", "@apps");
            Add(apps, App("app.discord", "Discord", Runs("Discord"), UserProfiles.Roaming(@"discord\Cache", @"discord\Code Cache", @"discord\GPUCache")));
            Add(apps, App("app.telegram", "Telegram", Runs("Telegram"), TelegramCache));
            Add(apps, App("app.teams", "Microsoft Teams", Runs("ms-teams", "Teams"), () => UserProfiles.Roaming(@"Microsoft\Teams\Cache", @"Microsoft\Teams\Code Cache", @"Microsoft\Teams\GPUCache",
                @"Microsoft\Teams\Service Worker\CacheStorage", @"Microsoft\Teams\tmp")().Concat(NewTeams())));
            Add(apps, App("app.slack", "Slack", Runs("slack"), UserProfiles.Roaming(@"Slack\Cache", @"Slack\Code Cache", @"Slack\GPUCache", @"Slack\Service Worker\CacheStorage")));
            Add(apps, App("app.zoom", "Zoom", Runs("Zoom"), UserProfiles.Roaming(@"Zoom\data\Cache", @"Zoom\logs")));
            Add(apps, App("app.spotify", "Spotify", Runs("Spotify"), UserProfiles.Local(@"Spotify\Storage", @"Spotify\Data")));
            Add(apps, App("app.steam", "Steam", Runs("steam", "steamwebhelper"), UserProfiles.Local(@"Steam\htmlcache")));
            Add(apps, App("app.epic", "Epic Games Launcher", Runs("EpicGamesLauncher"), UserProfiles.Local(@"EpicGamesLauncher\Saved\webcache", @"EpicGamesLauncher\Saved\webcache_4147",
                @"EpicGamesLauncher\Saved\webcache_4430", @"EpicGamesLauncher\Saved\Logs")));
            // Editors built on the same base keep the same folders.
            Add(apps, App("app.vscode", "Visual Studio Code", Runs("Code"), Editor("Code")));
            Add(apps, App("app.vscodium", "VSCodium", Runs("VSCodium"), Editor("VSCodium")));
            Add(apps, App("app.cursor", "Cursor", Runs("Cursor"), Editor("Cursor")));
            Add(apps, App("app.windsurf", "Windsurf", Runs("Windsurf"), Editor("Windsurf")));

            Add(apps, App("app.rdp", L.En ? "Remote Desktop" : "удалённого рабочего стола", Runs("mstsc", "msrdc"), UserProfiles.Local(@"Microsoft\Terminal Server Client\Cache")));
            Add(apps, App("app.java", "Java", Runs("javaw", "java", "jp2launcher", "javaws"), UserProfiles.LocalLow(@"Sun\Java\Deployment\cache")));
            Add(apps, new CleanItem
            {
                Id = "app.1c", Ru = "Кэш 1С:Предприятия", En = "1C:Enterprise cache", DefaultOn = false, Busy = Runs("1cv8", "1cv8c", "1cv8s", "1cv7", "1cv7s"),
                NoteRu = "Список баз и настройки остаются", NoteEn = "The list of databases and the settings stay",
                // Every database has a folder with a GUID for a name; the list of databases and the settings stand beside them.
                Roots = () => UserProfiles.Local(@"1C\1cv8", @"1C\1cv82")().SelectMany(d => SubFolders(d)).Where(d => { Guid id; return Guid.TryParseExact(Path.GetFileName(d), "D", out id); }),
            });

            var dev = Group(groups, "dev", "Кэш разработчика", "Developer caches", "Пакеты скачаются заново при следующей сборке", "Packages are downloaded again on the next build", "@packet");
            Add(dev, Dev("dev.npm", "npm", UserProfiles.Local("npm-cache")));
            Add(dev, Dev("dev.yarn", "Yarn", UserProfiles.Local(@"Yarn\Cache")));
            Add(dev, Dev("dev.pip", "pip", UserProfiles.Local(@"pip\cache")));
            Add(dev, Dev("dev.nuget", "NuGet (HTTP)", UserProfiles.Local(@"NuGet\v3-cache", @"NuGet\http-cache")));
            Add(dev, Dev("dev.uv", "uv (Python)", UserProfiles.Local(@"uv\cache")));
            Add(dev, Dev("dev.go", "Go", UserProfiles.Local("go-build")));
            Add(dev, Dev("dev.cargo", "Cargo (Rust)", UserProfiles.Home(@".cargo\registry\cache", @".cargo\registry\src")));
            Add(dev, Dev("dev.composer", "Composer (PHP)", UserProfiles.Local(@"Composer\files", @"Composer\repo", @"Composer\vcs")));
            Add(dev, Dev("dev.gradle", "Gradle", UserProfiles.Home(@".gradle\caches")));

            var gpu = Group(groups, "gpu", "Шейдеры и драйверы", "Shaders and drivers", "Создаются заново при запуске игр и программ", "Made anew when games and programs start", "@gpu");
            Add(gpu, new CleanItem
            {
                Id = "gpu.d3d", Ru = "Кэш шейдеров DirectX", En = "DirectX shader cache", DefaultOn = false,
                Roots = UserProfiles.Local("D3DSCache"),
            });
            Add(gpu, new CleanItem
            {
                Id = "gpu.nvidia", Ru = "Кэш шейдеров NVIDIA", En = "NVIDIA shader cache", DefaultOn = false,
                Roots = Both(UserProfiles.Local(@"NVIDIA\DXCache", @"NVIDIA\GLCache"), Path.Combine(ProgData, @"NVIDIA Corporation\NV_Cache")),
            });
            Add(gpu, new CleanItem
            {
                Id = "gpu.amd", Ru = "Кэш шейдеров AMD", En = "AMD shader cache", DefaultOn = false,
                Roots = UserProfiles.Local(@"AMD\DxCache", @"AMD\DxcCache", @"AMD\GLCache", @"AMD\VkCache"),
            });
            Add(gpu, new CleanItem
            {
                Id = "gpu.intel", Ru = "Кэш шейдеров Intel", En = "Intel shader cache", DefaultOn = false,
                Roots = UserProfiles.Local(@"Intel\ShaderCache"),
            });

            Add(gpu, new CleanItem
            {
                Id = "gpu.setup", Ru = "Распакованные установщики драйверов", En = "Unpacked driver installers", DefaultOn = false,
                NoteRu = "NVIDIA и AMD, старше недели; драйверы остаются", NoteEn = "NVIDIA and AMD, older than a week; the drivers stay",
                // (C:\AMD itself is too near to the root of the drive for the safety rules: what is in it.)
                Roots = () => SubFolders(Path.Combine(SystemDrive, "AMD")).Concat(new[] { Path.Combine(SystemDrive, @"NVIDIA\DisplayDriver"), Path.Combine(ProgData, @"NVIDIA Corporation\Downloader") }),
                MinAgeHours = 24 * 7,
            });

            Add(gpu, new CleanItem
            {
                Id = "gpu.steam", Ru = "Кэш шейдеров Steam", En = "Steam shader cache", DefaultOn = false, Busy = Runs("steam", "steamwebhelper"),
                NoteRu = "Во всех библиотеках игр; игры остаются", NoteEn = "In every game library; the games stay",
                Roots = () => SteamLibraries().Select(l => Path.Combine(l, @"steamapps\shadercache")),
            });

            var logs = Group(groups, "log", "Логи и дампы", "Logs and dumps", "Отчёты об ошибках и аварийные дампы памяти", "Error reports and crash memory dumps", "@report");
            Add(logs, new CleanItem
            {
                Id = "log.wer", Ru = "Отчёты об ошибках Windows", En = "Windows error reports",
                Roots = Both(UserProfiles.Local(@"Microsoft\Windows\WER"), Path.Combine(ProgData, @"Microsoft\Windows\WER\ReportArchive"),
                          Path.Combine(ProgData, @"Microsoft\Windows\WER\ReportQueue"), Path.Combine(ProgData, @"Microsoft\Windows\WER\Temp")),
            });
            Add(logs, new CleanItem
            {
                Id = "log.crashdumps", Ru = "Дампы сбоев программ", En = "App crash dumps",
                Roots = () => UserProfiles.Local("CrashDumps")().Concat(UserProfiles.ServiceLocals().Select(d => Path.Combine(d, "CrashDumps"))),
            });
            Add(logs, new CleanItem
            {
                Id = "log.minidump", Ru = "Дампы памяти Windows", En = "Windows memory dumps",
                NoteRu = "Нужны только для разбора «синих экранов»", NoteEn = "Only needed to analyze blue screens",
                Roots = P(Path.Combine(Win, "Minidump"), Path.Combine(Win, "MEMORY.DMP"), Path.Combine(Win, "LiveKernelReports")),
            });
            Add(logs, new CleanItem
            {
                Id = "log.winlogs", Ru = "Журналы установки Windows", En = "Windows setup logs", DefaultOn = false, Risky = true,
                NoteRu = "Старше 30 дней; могут понадобиться для диагностики", NoteEn = "Older than 30 days; may be needed for troubleshooting",
                Roots = P(Path.Combine(Win, "Logs"), Path.Combine(Win, @"Panther")), Patterns = new[] { "*.log", "*.etl", "*.cab" }, MinAgeHours = 24 * 30,
            });

            if (drive.Length > 0 && !system)
            {
                var root = Group(groups, "root", "Папки в корне диска", "Folders in the root of the drive", "Посмотрите, что в них, прежде чем отмечать", "Look at what is in them before ticking", "@folder");
                Add(root, new CleanItem
                {
                    Id = "root.temp", Ru = "Папка Temp", En = "The Temp folder", DefaultOn = false, Risky = true, MinAgeHours = 24 * 30,
                    NoteRu = drive + "Temp, файлы старше 30 дней", NoteEn = drive + "Temp, files older than 30 days",
                    Roots = P(drive + "Temp"),
                });
                Add(root, new CleanItem
                {
                    Id = "root.found", Ru = "Обломки файлов после проверки диска", En = "File fragments left by a disk check", DefaultOn = false, Risky = true, Recursive = false,
                    NoteRu = "FOUND.000…, *.CHK; старше 30 дней", NoteEn = "FOUND.000…, *.CHK; older than 30 days", MinAgeHours = 24 * 30, Patterns = new[] { "*.CHK" },
                    Roots = () => SubFolders(drive).Where(d => System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(d), @"^FOUND\.\d{3}$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)),
                });
            }

            groups.RemoveAll(g => g.Items.Count == 0);
            return groups;
        }

        /// <summary>The places of Store apps: in every profile, and on the drives apps were moved to (D:\WpSystem\SID\…).</summary>
        static IEnumerable<string> Packages()
        {
            foreach (string all in UserProfiles.Local("Packages")())
                foreach (string p in SubFolders(all)) yield return p;
            if (!Secure.IsElevated) yield break;
            foreach (var d in Drives.All())
                foreach (string user in SubFolders(Path.Combine(d.Root, "WpSystem")))
                    foreach (string p in SubFolders(Path.Combine(user, @"AppData\Local\Packages"))) yield return p;
        }

        /// <summary>
        /// Data folders of Store apps ("…\\Packages\\Name_13letters") whose app is not on the PC in any form, untouched for a month
        /// (while an app is being updated it may be missing for a moment). Nothing at all when Windows does not say what there is.
        /// </summary>
        static IEnumerable<string> GoneStoreApps()
        {
            var there = StoreApps.Families();
            if (there == null) return new string[0];
            var before = DateTime.UtcNow.AddDays(-30);
            return Packages().Where(p =>
            {
                string name = Path.GetFileName(p);
                // (Sandboxes of ordinary programs have folders here as well: their names are not those of a package.)
                if (!System.Text.RegularExpressions.Regex.IsMatch(name, @"^[\w.\-]+_[0-9a-hjkmnp-tv-z]{13}$") || there.Contains(name)) return false;
                try
                {
                    foreach (string at in new[] { p, Path.Combine(p, @"Settings\settings.dat"), Path.Combine(p, "LocalState"), Path.Combine(p, "LocalCache") })
                        if ((File.Exists(at) || Directory.Exists(at)) && File.GetLastWriteTimeUtc(at) > before) return false;
                    return true;
                }
                catch (IOException) { return false; }
                catch (UnauthorizedAccessException) { return false; }
            }).ToList();
        }

        /// <summary>The folders Steam keeps games in, on every drive.</summary>
        static IEnumerable<string> SteamLibraries()
        {
            var found = new List<string>();
            try
            {
                string main;
                using (var b = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry32))
                using (var k = b.OpenSubKey(@"SOFTWARE\Valve\Steam")) main = k != null ? k.GetValue("InstallPath") as string : null;
                if (!Drives.IsLocal(main)) return found;
                found.Add(main);
                string list = Path.Combine(main, @"steamapps\libraryfolders.vdf");
                if (File.Exists(list))
                    foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(list), "\"path\"\\s+\"([^\"]+)\""))
                        found.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (System.Security.SecurityException) { }
            return found;
        }

        static CleanGroup Group(List<CleanGroup> groups, string id, string ru, string en, string dru, string den, string glyph)
        {
            var g = new CleanGroup { Id = id, Ru = ru, En = en, DescRu = dru, DescEn = den, Glyph = glyph };
            groups.Add(g);
            return g;
        }

        /// <summary>Adds the item only when something of it exists on this PC.</summary>
        static void Add(CleanGroup g, CleanItem item)
        {
            item.Drive = at ?? "";
            if (item.Special != Special.None || item.ExistingRoots().Any()) g.Items.Add(item);
        }

        /// <summary>The caches of an editor made of Visual Studio Code.</summary>
        static Func<IEnumerable<string>> Editor(string dir)
        {
            return UserProfiles.Roaming(new[] { "Cache", "CachedData", "Code Cache", "GPUCache", "CachedExtensionVSIXs" }.Select(d => dir + "\\" + d).ToArray());
        }

        /// <summary>The new Teams is a Store app; its web part keeps a cache in every profile of its own.</summary>
        static IEnumerable<string> NewTeams()
        {
            foreach (string web in UserProfiles.Local(@"Packages\MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams\EBWebView")())
                foreach (string profile in SubFolders(web))
                    foreach (string d in new[] { "Cache", "Code Cache", "GPUCache", @"Service Worker\CacheStorage" })
                        yield return Path.Combine(profile, d);
        }

        /// <summary>Pictures and videos Telegram keeps to show them faster (every account: user_data, user_data#2…); messages are not there.</summary>
        static IEnumerable<string> TelegramCache()
        {
            foreach (string tdata in UserProfiles.Roaming(@"Telegram Desktop\tdata")())
                foreach (string data in SubFolders(tdata).Where(d => Path.GetFileName(d).StartsWith("user_data", StringComparison.OrdinalIgnoreCase)))
                {
                    yield return Path.Combine(data, "cache");
                    yield return Path.Combine(data, "media_cache");
                }
        }

        static CleanItem App(string id, string name, Func<bool> busy, Func<IEnumerable<string>> roots)
        {
            return new CleanItem { Id = id, Ru = "Кэш " + name, En = name + " cache", Roots = roots, Busy = busy };
        }

        static CleanItem Dev(string id, string name, Func<IEnumerable<string>> roots)
        {
            return new CleanItem { Id = id, Ru = "Кэш " + name, En = name + " cache", DefaultOn = false, Roots = roots };
        }

        static Func<IEnumerable<string>> Both(Func<IEnumerable<string>> perUser, params string[] shared)
        {
            return () => perUser().Concat(shared);
        }

        /// <summary>
        /// Temp of every profile, and the places TEMP was moved to (usually it is AppData\Local\Temp or, on terminal
        /// servers, a per-session folder inside it).
        /// </summary>
        static IEnumerable<string> UserTemp()
        {
            // (UserProfiles tells where TEMP was moved to, when that place may be cleaned at all.)
            var roots = UserProfiles.Local("Temp")().Concat(UserProfiles.LocalLow("Temp")()).ToList();
            foreach (var p in UserProfiles.All) if (p.OtherTemp != null && !roots.Any(r => FileOps.IsUnder(p.OtherTemp, r))) roots.Add(p.OtherTemp);
            return roots;
        }
    }
}
