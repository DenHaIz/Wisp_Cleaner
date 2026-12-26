using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace Wisp
{
    /// <summary>Manual clean-up of programs: tick the unneeded ones and remove them with one button.</summary>
    class AppsPage : Page
    {
        readonly Panel toolbar = new BufferedPanel(), listHost = new ListFrame(), content = new BufferedPanel();
        readonly Segmented filter;
        readonly FlatButton btnUninstall, btnForce, btnRefresh, btnClear, btnRegistry, btnExport;
        readonly SearchBox search = new SearchBox();
        readonly ThemedListView lv = new ThemedListView();
        readonly Dictionary<string, Bitmap> icons = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);
        readonly System.Windows.Forms.Timer searchDebounce = new System.Windows.Forms.Timer { Interval = 200 };
        readonly SoftTip tip = new SoftTip();
        readonly ContextMenuStrip menu = new ContextMenuStrip();
        ToolStripMenuItem miUninstall, miFor, miForce, miRestore, miEntry, miFolder, miRegistry, miSearch, miCopy, miRefresh, miExport;
        ToolStripSeparator menuLine;

        List<InstalledApp> apps = new List<InstalledApp>();
        bool loading, storeLoading, uninstalling, loaded;
        volatile bool stopRequested;
        Activity loadTask, queueTask;
        public override bool Working { get { return uninstalling; } }

        public AppsPage(IHost host) : base(host)
        {
            toolbar.Dock = DockStyle.Top;
            toolbar.Height = S(60);
            filter = new Segmented(new[] { "", "", "", "" }, new[] { "", "", "", "" }, 0);
            filter.SelectedIndexChanged += (s, e) => Transition.Through(listHost, Render, filter.Side, true);
            btnUninstall = Button("@trash", ButtonKind.Danger);
            btnUninstall.Click += (s, e) => DoUninstall(Checked());
            Reserve(btnUninstall, "Удалить", "Remove", " (888)");
            btnForce = Button("@bolt");
            btnForce.Click += (s, e) => DoForce(Checked());
            btnClear = Button("@close", ButtonKind.Ghost);
            btnClear.Click += (s, e) => { lv.SetAllChecked(false); UpdateButtons(); };
            btnRefresh = Button("@refresh", ButtonKind.Ghost);
            btnRefresh.Click += (s, e) => RefreshData();
            btnRegistry = Button("@wrench");
            btnRegistry.Click += (s, e) => DoRegistryClean();
            btnExport = Button("@download", ButtonKind.Ghost);
            btnExport.Click += (s, e) => Export();
            search.TextChanged += (s, e) => { searchDebounce.Stop(); searchDebounce.Start(); };
            searchDebounce.Tick += (s, e) =>
            {
                searchDebounce.Stop();
                Transition.CrossFade(listHost, Render, 160);
            };
            foreach (Control c in new Control[] { filter, btnUninstall, btnForce, btnClear, btnRegistry, btnExport, btnRefresh, search }) toolbar.Controls.Add(c);
            toolbar.Resize += (s, e) => LayoutToolbar();

            lv.CheckBoxesEx = true;
            lv.Icons = icons;
            lv.Numeric = new[] { false, false, true, true, false, false };
            lv.SortColumn = 0;
            lv.DotColumn = 5;
            lv.CheckChanged += (s, e) => UpdateButtons();
            BuildMenu();
            lv.MouseUp += (s, e) => { if (e.Button == MouseButtons.Right && PrepareMenu(e.Location, true)) menu.Show(lv, e.Location); };
            // The menu key and Shift+F10: at the focused row.
            lv.KeyUp += (s, e) =>
            {
                if (e.KeyCode != Keys.Apps && !(e.KeyCode == Keys.F10 && e.Shift)) return;
                var row = lv.FocusedItem;
                var at = row != null ? new Point(S(40), row.Bounds.Bottom) : new Point(S(40), S(60));
                if (PrepareMenu(at, false)) menu.Show(lv, at);
                e.Handled = true;
            };
            foreach (int w in new[] { 300, 200, 100, 120, 130, 200 }) lv.Columns.Add("", S(w));
            lv.ColumnWeights = new[] { 0.29f, 0.2f, 0.1f, 0.12f, 0.13f, 0.16f };
            lv.ColumnMins = new[] { 180, 120, 72, 96, 96, 120 };
            lv.Loading = true;
            lv.DefaultGlyph = "@apps";
            lv.Dock = DockStyle.Fill;
            listHost.Controls.Add(lv);

            content.Padding = new Padding(S(16), 0, S(16), S(4));
            content.Dock = DockStyle.Fill;
            content.Controls.Add(listHost);
            listHost.Dock = DockStyle.Fill;
            Controls.Add(content);
            Controls.Add(toolbar);
        }

        public override void ApplyTheme()
        {
            base.ApplyTheme();
            foreach (Control c in Controls) c.BackColor = Theme.Current.Bg;
            listHost.BackColor = Theme.Current.Surface;
            search.ApplyTheme();
            lv.ApplyTheme();
        }

        public override void ApplyLanguage()
        {
            filter.SetTexts(new[] { L.T("Все", "All"), L.T("Классические", "Desktop"), "Microsoft Store", L.T("Скрытые", "Hidden") });
            tip.SetToolTip(filter, L.T("Скрытые — системные компоненты и записи без деинсталлятора: Windows их не показывает",
                "Hidden: system components and entries without an uninstaller, which Windows does not show"));
            search.SetCue(L.T("Поиск", "Search"));
            tip.SetToolTip(btnExport, L.T("Все программы из списка — в файл для Excel (CSV)", "Every program on the list to a file for Excel (CSV)"), L.T("Сохранить список", "Save the list"));
            tip.SetToolTip(btnRefresh, L.T("Прочитать список заново (F5)", "Read the list again (F5)"), L.T("Обновить", "Refresh"));
            tip.SetToolTip(btnClear, L.T("Снять отметки со всех программ", "Untick every program"), L.T("Снять отметки", "Clear ticks"));
            tip.SetToolTip(btnUninstall, L.T("Где возможно — тихо, без окон. Иначе откроется мастер удаления самой программы",
                "Silently where possible; otherwise the program's own uninstaller opens"));
            tip.SetToolTip(btnForce, L.T("Для программ, которые не удаляются: без их деинсталлятора убрать папку, службы, задачи, ярлыки, автозапуск и записи реестра",
                "For programs that will not uninstall: remove their folder, services, tasks, shortcuts, autostart and registry entries without their uninstaller"));
            tip.SetToolTip(btnRegistry, L.T("Найти записи реестра, которые ссылаются на удалённые файлы",
                "Find registry entries that point at deleted files"));
            miUninstall.Text = L.T("Удалить", "Uninstall");
            miFor.Text = L.T("Удалить только у…", "Uninstall only for…");
            miForce.Text = L.T("Принудительное удаление…", "Force uninstall…");
            miRestore.Text = L.T("Вернуть запись в список программ", "Bring the entry back to the programs list");
            miRefresh.Text = L.T("Обновить список", "Refresh the list");
            miExport.Text = L.T("Сохранить список…", "Save the list…");
            miEntry.Text = L.T("Убрать только запись из списка", "Remove the list entry only");
            miFolder.Text = L.T("Открыть папку программы", "Open the program folder");
            miRegistry.Text = L.T("Показать в редакторе реестра", "Show in Registry Editor");
            miSearch.Text = L.T("Найти в интернете", "Search the web");
            miCopy.Text = L.T("Копировать название", "Copy the name");
            string[] cols = { L.T("Программа", "Program"), L.T("Издатель", "Publisher"), L.T("Размер", "Size"),
                              L.T("Установлена", "Installed"), L.T("Тип", "Type"), L.T("Состояние", "Status") };
            for (int i = 0; i < cols.Length; i++) lv.Columns[i].Text = cols[i];
            if (loaded) Render();
            UpdateButtons();
            LayoutToolbar();
        }

        public override void ApplyScale()
        {
            toolbar.Height = S(60);
            content.Padding = new Padding(S(16), 0, S(16), S(4));
            LayoutToolbar();
        }

        void LayoutToolbar()
        {
            int x = S(16), y = (toolbar.Height - S(Theme.ControlH)) / 2;
            filter.Location = new Point(x, y);
            x = filter.Right + S(16);
            // Narrow window: the buttons give up their words one by one, the least needed first (their notes explain them).
            // At the right, always in the same place: save, refresh, search.
            int right = S(16) + S(150) + S(8) + btnRefresh.Width + btnExport.Width + S(12);
            var buttons = new[] { btnClear, btnRegistry, btnForce, btnUninstall };
            var words = new[] { L.T("Снять отметки", "Clear ticks"), L.T("Чистка реестра", "Registry clean-up"), L.T("Принудительно", "Force"), RemoveText };
            // Nothing here depends on the ticks: "Clear ticks" keeps its place while there are none, and "Remove" its width whatever
            // it counts. (They used to come and go with the first tick, and the others jumped aside and lost their words.)
            var widths = buttons.Select((b, i) => b.WidthFor(words[i])).ToArray();
            int bare = btnForce.WidthFor(""), folded = 0, room = toolbar.Width - x - right;
            Func<int> need = () => widths.Select((w, i) => (i < folded ? bare : w) + S(8)).Sum();
            while (folded < buttons.Length - 1 && need() > room) folded++;
            // The smallest window: the search is shorter, and saving the list is in the right-click menu only.
            bool export = need() <= room + S(50);
            btnExport.Visible = export;
            for (int i = 0; i < buttons.Length; i++)
            {
                string want = i < folded ? "" : words[i];
                if (buttons[i].Text != want) SetButton(buttons[i], want);
            }
            Show(btnClear, Checked().Count > 0);
            foreach (var b in new[] { btnUninstall, btnForce, btnRegistry, btnClear })
            {
                b.Location = new Point(x, y);
                x = b.Right + S(8);
            }
            int sw = Math.Max(S(90), Math.Min(S(260), toolbar.Width - x - btnRefresh.Width - (export ? btnExport.Width + S(4) : 0) - S(8) - S(16) - S(4)));
            search.SetBounds(toolbar.Width - S(16) - sw, y, sw, S(Theme.ControlH));
            btnRefresh.Location = new Point(search.Left - S(8) - btnRefresh.Width, y);
            btnExport.Location = new Point(btnRefresh.Left - S(4) - btnExport.Width, y);
        }

        bool clearShown = true;

        /// <summary>It fades at its place; nothing else moves for it.</summary>
        void Show(FlatButton b, bool on)
        {
            if (clearShown == on) return;
            clearShown = on;
            if (!Visible) b.Visible = on;
            else if (on) b.Appear();
            else b.Vanish();
        }

        string RemoveText { get { int n = Checked().Count; return L.T("Удалить", "Remove") + (n > 0 ? " (" + n + ")" : ""); } }

        public override void FocusSearch() { search.FocusBox(); }

        protected override void FirstActivate()
        {
            Load();
            // Files queued for deletion at the restart: after one, what is still there is reported.
            var th = new Thread(() =>
            {
                var left = PendingCheck.StillThere();
                if (left.Count == 0) return;
                Post(() => ThemedDialog.Info(Host.Window, L.T("После перезагрузки удалилось не всё", "Not everything went at the restart"),
                    L.T("Эти файлы должны были удалиться при перезагрузке, но остались на месте (их защищает другая программа или Windows):\n\n",
                        "These files were to go at the restart but are still there (another program or Windows protects them):\n\n") +
                    string.Join("\n", left.Take(15)) + (left.Count > 15 ? "\n…" : ""), true));
            }) { IsBackground = true };
            th.Start();
        }

        public override void RefreshData()
        {
            if (!uninstalling) Load();
        }

        // ---------- loading ----------

        void Load()
        {
            if (loading || storeLoading) return;
            loading = storeLoading = true;
            loadTask = Host.BeginTask(L.T("Чтение списка программ…", "Reading the list of programs…"), 2, 4000, null, !Visible);
            UpdateButtons();
            var known = new HashSet<string>(icons.Keys, StringComparer.OrdinalIgnoreCase);
            var th = new Thread(() =>
            {
                var win32 = new List<InstalledApp>();
                // Signed-out users' registry is loaded once for both reads.
                try
                {
                    using (UserHives.LoadAll())
                    {
                        try { win32 = Win32Apps.Load(); } catch { }
                        // Programs removed not completely (no entry, but still on the disk) are listed with the rest.
                        try { win32.AddRange(OrphanApps.Find(win32)); } catch { }
                    }
                }
                catch { }
                var newIcons = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);
                foreach (var a in win32)
                {
                    if (a.Icon == null || known.Contains(a.Icon) || newIcons.ContainsKey(a.Icon)) continue;
                    try
                    {
                        var bmp = Win32Apps.LoadIcon(a.Icon);
                        if (bmp != null) newIcons[a.Icon] = bmp;
                    }
                    catch { }
                }
                Post(() => ApplyData(win32, newIcons, AppKind.Win32));

                var store = new List<InstalledApp>();
                try { store = StoreApps.Load(); } catch { }
                var storeIcons = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);
                foreach (var a in store)
                {
                    if (a.Icon == null || known.Contains(a.Icon) || storeIcons.ContainsKey(a.Icon)) continue;
                    try
                    {
                        var bmp = StoreApps.LoadLogo(a.Icon);
                        if (bmp != null) storeIcons[a.Icon] = bmp;
                    }
                    catch { }
                }
                Post(() => ApplyData(store, storeIcons, AppKind.Store));

                // Sizes that the registry does not report: measure the install folder.
                foreach (var a in win32.Concat(store))
                {
                    // A folder such as C:\ or Program Files itself says nothing about one program's size.
                    if (a.Size >= 0 || a.InstallLocation.Length == 0 || !FileOps.IsSafeRoot(a.InstallLocation)) continue;
                    long size = 0;
                    try { size = FileOps.DirSize(a.InstallLocation); } catch { }
                    if (size <= 0) continue;
                    var app = a;
                    Post(() => { app.Size = size; UpdateRow(app); });
                }
            }) { IsBackground = true, Priority = ThreadPriority.BelowNormal };
            th.SetApartmentState(ApartmentState.STA);
            th.Start();
        }

        void ApplyData(List<InstalledApp> list, Dictionary<string, Bitmap> newIcons, AppKind kind)
        {
            foreach (var kv in newIcons) icons[kv.Key] = kv.Value;
            // Keep ticks across a refresh — by the entry itself: copies of one program for different users are separate rows.
            var ticked = new HashSet<string>(apps.Where(a => a.Checked).Select(TickKey), StringComparer.OrdinalIgnoreCase);
            foreach (var a in list) a.Checked = ticked.Contains(TickKey(a));
            apps = apps.Where(a => a.Kind != kind).Concat(list).ToList();
            if (kind == AppKind.Win32) { loading = false; if (loadTask != null) loadTask.Stage(1, L.T("Чтение приложений Microsoft Store…", "Reading Microsoft Store apps…")); }
            else
            {
                storeLoading = false;
                Host.EndTask(loadTask);
                loadTask = null;
            }
            loaded = true;
            Transition.CrossFade(listHost, Render, kind == AppKind.Win32 ? 300 : 200);
            UpdateButtons();
        }

        static string TickKey(InstalledApp a)
        {
            if (a.Kind == AppKind.Store) return "store|" + a.PackageFullName + "|" + a.UserSid;
            if (a.Orphan) return "orphan|" + a.InstallLocation;
            return a.Hive + "|" + a.View + "|" + a.KeyPath + "\\" + a.KeyName;
        }

        static string RowStatus(InstalledApp a)
        {
            if (a.StatusText.Length > 0) return a.StatusText;
            if (a.Kind == AppKind.Store && a.Everyone && a.Users.Count == 0)
                return a.Provisioned == true ? L.T("Ставится новым пользователям", "Given to new users") : L.T("Только место на диске", "Only takes disk space");
            if (a.Orphan) return a.Evidence;
            if (a.Managed && !a.Broken) return L.T("Ставит организация", "Installed by the organization");
            if (a.Broken) return L.T("Деинсталлятор не найден", "Uninstaller is missing");
            if (!a.CanRunUninstaller) return L.T("Только принудительно", "Force uninstall only");
            return a.CanQuiet ? L.T("Тихое удаление", "Silent removal") : L.T("Мастер удаления", "Uninstall wizard");
        }

        string[] Cells(InstalledApp a)
        {
            return new[]
            {
                a.Name, a.Publisher, a.Size > 0 ? L.Size(a.Size) : "",
                a.InstallDate.HasValue ? L.Date(a.InstallDate.Value) : "", a.KindText, RowStatus(a)
            };
        }

        void Render()
        {
            string q = search.Text.Trim();
            int f = filter.SelectedIndex;
            var rows = new List<ListViewItem>();
            foreach (var a in apps)
            {
                if (f == 3 ? !a.Hidden : a.Hidden) continue;
                if (f == 1 && a.Kind != AppKind.Win32) continue;
                if (f == 2 && a.Kind != AppKind.Store) continue;
                if (q.Length > 0 && a.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0 &&
                    a.Publisher.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
                rows.Add(new ListViewItem(Cells(a)) { Tag = a });
            }
            lv.BeginUpdate();
            lv.Items.Clear();
            lv.ResetRowStates();
            lv.Items.AddRange(rows.ToArray());
            lv.Sort();
            lv.EndUpdate();
            lv.Loading = !loaded || (f == 2 && storeLoading);
            lv.Refit();
            lv.EmptyGlyph = q.Length > 0 ? "@search" : "@apps";
            if (q.Length > 0) lv.EmptyText = L.T("Ничего не найдено по запросу ", "Nothing matches ") + L.Quote(q);
            else if (f == 2 && storeLoading) lv.EmptyText = L.T("Загрузка приложений Microsoft Store…", "Loading Microsoft Store apps…");
            else if (f == 3) lv.EmptyText = L.T("Скрытых записей нет", "No hidden entries");
            else lv.EmptyText = L.T("Программ нет", "No programs");
            Host.UpdateStatus();
        }

        ListViewItem RowOf(InstalledApp a)
        {
            foreach (ListViewItem it in lv.Items) if (it.Tag == a) return it;
            return null;
        }

        void UpdateRow(InstalledApp a)
        {
            var row = RowOf(a);
            if (row == null) return;
            var cells = Cells(a);
            for (int i = 0; i < cells.Length; i++)
                if (row.SubItems[i].Text != cells[i]) row.SubItems[i].Text = cells[i];
        }

        List<InstalledApp> Checked()
        {
            return apps.Where(a => a.Checked).ToList();
        }

        InstalledApp FocusedApp()
        {
            var row = lv.FocusedItem;
            return row != null ? row.Tag as InstalledApp : null;
        }

        void UpdateButtons()
        {
            var sel = Checked();
            // Not while the list is being read again: rows read before a removal would bring the program back.
            btnUninstall.Enabled = sel.Count > 0 && !uninstalling && !loading;
            btnForce.Enabled = sel.Any(a => a.Kind == AppKind.Win32) && !uninstalling && !loading;
            btnClear.Enabled = sel.Count > 0 && !uninstalling;
            btnRefresh.Enabled = !loading && !storeLoading && !uninstalling;
            btnRegistry.Enabled = !uninstalling && !loading;
            btnExport.Enabled = loaded && apps.Count > 0;
            filter.Enabled = !uninstalling;
            LayoutToolbar();
            Host.UpdateStatus();
        }

        public override string Status
        {
            get
            {
                if (!loaded) return L.T("Загрузка…", "Loading…");
                var sel = Checked();
                var shown = apps.Where(a => !a.Hidden).ToList();
                string s = string.Format(L.T("Программ: {0}  ·  классических: {1}  ·  из Microsoft Store: {2}", "Programs: {0}  ·  desktop: {1}  ·  Microsoft Store: {2}"),
                    shown.Count, shown.Count(a => a.Kind == AppKind.Win32), storeLoading ? "…" : shown.Count(a => a.Kind == AppKind.Store).ToString());
                int orphans = shown.Count(a => a.Orphan);
                if (orphans > 0) s += string.Format(L.T("  ·  удалены не до конца: {0}", "  ·  removed not completely: {0}"), orphans);
                int broken = shown.Count(a => a.Broken);
                if (broken > 0) s += string.Format(L.T("  ·  без деинсталлятора: {0}", "  ·  without uninstaller: {0}"), broken);
                int hidden = apps.Count(a => a.Hidden);
                if (hidden > 0) s += string.Format(L.T("  ·  скрытых: {0}", "  ·  hidden: {0}"), hidden);
                if (UserProfiles.Many) s += string.Format(L.T("  ·  пользователей: {0}", "  ·  users: {0}"), UserProfiles.All.Count);
                var unread = UserHives.Failed;
                if (unread.Count > 0) s += L.T("  ·  реестр не открылся: ", "  ·  registry not readable: ") + string.Join(", ", unread.Take(3)) + (unread.Count > 3 ? "…" : "");
                if (sel.Count > 0)
                    s += string.Format(L.T("  ·  отмечено: {0} ({1})", "  ·  ticked: {0} ({1})"), sel.Count, L.Size(sel.Where(a => a.Size > 0).Sum(a => a.Size)));
                return s;
            }
        }

        static string FolderOf(InstalledApp a)
        {
            if (a == null) return null;
            if (a.InstallLocation.Length > 0 && Drives.HasDir(a.InstallLocation)) return a.InstallLocation;
            foreach (string cmd in new[] { a.Icon, a.UninstallString })
            {
                string exe = PathCheck.ExePath(cmd);
                if (string.IsNullOrEmpty(exe) || Path.GetFileName(exe).Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    string dir = Path.GetDirectoryName(exe);
                    if (Drives.HasDir(dir)) return dir;
                }
                catch { }
            }
            return null;
        }

        void OpenLocation(InstalledApp a)
        {
            string dir = FolderOf(a);
            if (dir == null) return;
            try { System.Diagnostics.Process.Start(Secure.Tool("explorer.exe"), "\"" + dir + "\""); }
            catch { }
        }

        // ---------- context menu (as in Bulk Crap Uninstaller) ----------

        void BuildMenu()
        {
            Func<string, EventHandler, ToolStripMenuItem> item = (glyph, click) =>
            {
                var mi = new ToolStripMenuItem { Tag = glyph };
                if (click != null) mi.Click += click;
                menu.Items.Add(mi);
                return mi;
            };
            miUninstall = item("@trash", (s, e) => DoUninstall(MenuTargets()));
            miFor = item("@id", null);
            miForce = item("@bolt", (s, e) => DoForce(MenuTargets()));
            miRestore = item("@undo", (s, e) => RestoreEntry(FocusedApp()));
            miEntry = item("@close", (s, e) => RemoveEntry(FocusedApp()));
            menu.Items.Add(new ToolStripSeparator());
            miFolder = item("@folder", (s, e) => OpenLocation(FocusedApp()));
            miRegistry = item("@list", (s, e) =>
            {
                var a = FocusedApp();
                if (a == null) return;
                try { Reg.ShowInRegedit(a.Hive, a.View, a.KeyPath + "\\" + a.KeyName); }
                catch (Exception ex) { Host.ShowToast(ex.Message, ToastKind.Error); }
            });
            miSearch = item("@globe", (s, e) =>
            {
                var a = FocusedApp();
                if (a == null) return;
                string q = a.Name + (a.Publisher.Length > 0 && a.Name.IndexOf(a.Publisher, StringComparison.OrdinalIgnoreCase) < 0 ? " " + a.Publisher : "");
                // Opened by the signed-in user's Explorer, so the browser does not get administrator rights.
                try { Secure.StartAsUser("explorer.exe", "\"https://www.google.com/search?q=" + Uri.EscapeDataString(q) + "\"", false); }
                catch (Exception ex) { Host.ShowToast(ex.Message, ToastKind.Error); }
            });
            miCopy = item("@copy", (s, e) =>
            {
                var a = FocusedApp();
                if (a == null) return;
                try { Clipboard.SetText(a.Name); }
                catch (System.Runtime.InteropServices.ExternalException) { }   // (another program holds the clipboard)
            });
            menuLine = new ToolStripSeparator();
            menu.Items.Add(menuLine);
            miExport = item("@download", (s, e) => Export());
            miRefresh = item("@refresh", (s, e) => RefreshData());
        }

        /// <summary>The ticked programs when the clicked one is among them, otherwise just the clicked one.</summary>
        List<InstalledApp> MenuTargets()
        {
            var a = FocusedApp();
            if (a == null) return new List<InstalledApp>();
            return a.Checked ? Checked() : new List<InstalledApp> { a };
        }

        /// <summary>Sets the menu up for the row under the mouse (or the focused row for Shift+F10); false when there is none.</summary>
        bool PrepareMenu(Point at, bool mouse)
        {
            var hit = mouse ? lv.GetItemAt(at.X, at.Y) : lv.FocusedItem;
            var a = hit != null ? hit.Tag as InstalledApp : null;
            // Over empty space only what concerns the whole list.
            foreach (ToolStripItem i in menu.Items) i.Visible = a != null || i == miRefresh || i == miExport;
            if (a != null)
            {
                lv.FocusedItem = hit;
                if (!hit.Selected)
                {
                    lv.SelectedItems.Clear();
                    hit.Selected = true;
                }
                bool win32 = a.Kind == AppKind.Win32;
                int n = a.Checked ? Checked().Count : 1;
                miUninstall.Text = n > 1 ? L.T("Удалить отмеченные (" + n + ")", "Uninstall ticked (" + n + ")") : L.T("Удалить", "Uninstall");
                miForce.Text = n > 1 ? L.T("Принудительно удалить отмеченные (" + n + ")…", "Force uninstall ticked (" + n + ")…") : L.T("Принудительное удаление…", "Force uninstall…");
                miUninstall.Enabled = !uninstalling;
                // A Store app several people have: for one of them only.
                miFor.Visible = a.Kind == AppKind.Store && a.Everyone && n == 1 && a.Users.Count > 1;
                miFor.Enabled = !uninstalling && !loading;
                miFor.DropDownItems.Clear();
                if (miFor.Visible)
                    foreach (string sid in a.Users)
                    {
                        string of = sid;
                        var u = UserProfiles.BySid(sid);
                        var mi = new ToolStripMenuItem(u != null ? u.Name : sid) { Tag = "@id" };
                        mi.Click += (s, e) => DoUninstall(new List<InstalledApp> { a.ForOne(of) });
                        miFor.DropDownItems.Add(mi);
                    }
                miForce.Enabled = !uninstalling && (win32 || n > 1);
                miRestore.Visible = a.BackupReg != null;
                miRestore.Enabled = !uninstalling;
                miEntry.Visible = !a.Orphan;
                miEntry.Enabled = !uninstalling && win32;
                miFolder.Enabled = FolderOf(a) != null;
                miRegistry.Visible = !a.Orphan;
                miRegistry.Enabled = win32 && !a.Offline;   // a signed-out user's registry is not loaded for regedit
            }
            miRefresh.Enabled = !loading && !storeLoading && !uninstalling;
            miExport.Enabled = btnExport.Enabled;
            ThemedRenderer.Dress(menu);
            return true;
        }

        // ---------- the list to a file ----------

        void Export()
        {
            string path;
            using (var d = new SaveFileDialog
            {
                Title = L.T("Сохранить список программ", "Save the list of programs"), Filter = L.T("Таблица CSV", "CSV table") + " (*.csv)|*.csv", DefaultExt = "csv",
                FileName = L.T("Программы ", "Programs ") + DateTime.Now.ToString("yyyy-MM-dd") + ".csv",
            })
            {
                if (d.ShowDialog(Host.Window) != DialogResult.OK) return;
                path = d.FileName;
            }
            try
            {
                File.WriteAllText(path, Csv(apps.Where(a => !a.Hidden).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)), new System.Text.UTF8Encoding(true));
                Host.ShowToast(L.T("Список сохранён: ", "The list is saved: ") + Path.GetFileName(path), ToastKind.Success);
            }
            catch (Exception ex) { Host.ShowToast(L.T("Список не сохранён: ", "The list was not saved: ") + ex.Message, ToastKind.Error); }
        }

        /// <summary>One line per program; the separator is the one Excel expects with the interface language's settings.</summary>
        internal static string Csv(IEnumerable<InstalledApp> list)
        {
            string sep = L.En ? "," : ";";
            var sb = new System.Text.StringBuilder();
            Action<string[]> line = cells => sb.Append(string.Join(sep, cells.Select(c => CsvCell(c)))).Append("\r\n");
            line(new[] { L.T("Программа", "Program"), L.T("Версия", "Version"), L.T("Издатель", "Publisher"), L.T("Размер, МБ", "Size, MB"), L.T("Установлена", "Installed"), L.T("Тип", "Type"), L.T("Папка", "Folder") });
            foreach (var a in list)
                line(new[] { a.Name, a.Version, a.Publisher, a.Size > 0 ? (a.Size / 1048576.0).ToString("0.#", L.Culture) : "", a.InstallDate.HasValue ? L.Date(a.InstallDate.Value) : "", a.KindText, a.InstallLocation });
            return sb.ToString();
        }

        /// <summary>Quoted; a name that begins like a formula is kept from being one when the table is opened.</summary>
        static string CsvCell(string s)
        {
            s = (s ?? "").Replace('\r', ' ').Replace('\n', ' ');
            if (s.Length > 0 && "=+-@\t".IndexOf(s[0]) >= 0) s = "'" + s;
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }

        // ---------- uninstall queue ----------

        /// <summary>Apps Windows allows removing, though much else depends on them.</summary>
        static readonly string[] vitalApps = { "Microsoft.WindowsStore", "Microsoft.DesktopAppInstaller", "Microsoft.StorePurchaseApp", "Microsoft.SecHealthUI", "Microsoft.WindowsTerminal", "MicrosoftWindows.Client.WebExperience" };

        static string Names(List<string> all) { return string.Join(", ", all.Take(6)) + (all.Count > 6 ? " +" + (all.Count - 6) : ""); }

        void DoUninstall(List<InstalledApp> queue)
        {
            if (queue.Count == 0 || uninstalling || loading || !Host.CanStartOperation()) return;
            if (storeLoading && queue.Any(a => a.Kind == AppKind.Store))
            {
                Host.ShowToast(L.T("Список приложений Microsoft Store ещё читается — секунду", "The list of Microsoft Store apps is still being read — one moment"), ToastKind.Info);
                return;
            }
            var runnable = queue.Where(a => a.CanRunUninstaller).ToList();
            int quiet = runnable.Count(a => a.CanQuiet);
            string msg = queue.Count == 1
                ? L.T("Удалить ", "Remove ") + L.Quote(queue[0].Name) + "?"
                : L.T("Удалить выбранные программы (" + queue.Count + ")?", "Remove the selected programs (" + queue.Count + ")?");
            msg += "\n\n" + (quiet == runnable.Count
                ? L.T("Программы удаляются тихо, по очереди.", "Programs are removed silently, one by one.")
                : L.T("Программы удаляются по очереди. Где тихое удаление невозможно (" + (runnable.Count - quiet) + "), откроется мастер удаления самой программы — пройдите его.",
                      "Programs are removed one by one. Where silent removal is not possible (" + (runnable.Count - quiet) + "), the program's own uninstaller opens — follow it."));
            if (runnable.Count < queue.Count)
                msg += L.T("\nУ " + (queue.Count - runnable.Count) + " из них деинсталлятор не запустить — их предложим удалить принудительно.",
                           "\n" + (queue.Count - runnable.Count) + " of them have no uninstaller that can run — they are offered for forced removal.");
            var managed = queue.Where(a => a.Managed).Select(a => L.Quote(a.Name)).ToList();
            if (managed.Count > 0)
                msg += L.T("\n\nВашей организацией (домен или Intune) установлено: ", "\n\nInstalled by your organization (domain or Intune): ") + Names(managed) +
                       L.T(". Удалённое может вернуться при следующем входе — чтобы ушло совсем, его должен убрать администратор домена.", ". It may come back at the next sign-in; only the domain's administrator can take it away for good.");
            var store = queue.Where(a => a.Kind == AppKind.Store).ToList();
            if (store.Count > 0)
            {
                var sids = store.Where(a => a.UserSid == null).SelectMany(a => a.Users).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                bool notMine = sids.Count == 1 && !string.Equals(sids[0], Secure.ShellSid, StringComparison.OrdinalIgnoreCase);
                var others = store.Where(a => a.UserSid == null).SelectMany(a => a.UserNames).Distinct(StringComparer.CurrentCultureIgnoreCase).ToList();
                msg += "\n\n" + (store.Count == 1 && store[0].UserSid != null
                    ? L.T("Приложение Microsoft Store удаляется только у пользователя ", "The Microsoft Store app is removed only for the user ") + (store[0].User != null ? store[0].User.Name : store[0].UserSid) + L.T(" вместе с его данными в нём.", ", with their data in it.")
                    : others.Count > 1
                        ? L.T("Приложения Microsoft Store удаляются у всех пользователей этого ПК (" + Names(others) + ") вместе с их данными и не вернутся новым пользователям. Удалить только у одного — в меню правой кнопки.",
                              "Microsoft Store apps are removed for every user of this PC (" + Names(others) + ") with their data, and new users do not get them. To remove one for a single person, use the right-click menu.")
                        : (notMine ? L.T("Это приложения пользователя " + Names(others) + ". ", "These are apps of the user " + Names(others) + ". ") : "") +
                          L.T("Приложения Microsoft Store удаляются вместе с их данными: сохранениями, настройками, входом в аккаунт.",
                              "Microsoft Store apps are removed with their data: saves, settings, sign-in."));
                var vital = store.Where(a => vitalApps.Any(v => a.PackageFamilyName.StartsWith(v + "_", StringComparison.OrdinalIgnoreCase))).ToList();
                if (vital.Count > 0)
                    msg += L.T("\n\nВнимание: ", "\n\nMind: ") + Names(vital.Select(a => L.Quote(a.Name)).ToList()) + L.T(" — часть Windows. Без магазина и установщика не поставить и не обновить другие приложения, вернуть их непросто.",
                        " belongs to Windows. Without the Store and the installer other apps cannot be installed or updated, and they are hard to bring back.");
                else if (store.Any(a => a.Hidden && a.Users.Count > 0))
                    msg += L.T("\n\nСреди них есть компоненты без своего значка: они могут быть нужны другим приложениям.", "\n\nSome are components without an icon of their own: other apps may need them.");
            }
            msg += L.T("\nПосле этого Wisp Cleaner предложит убрать оставшиеся папки и записи реестра.", "\nAfterwards Wisp Cleaner offers to remove leftover folders and registry keys.");
            if (!ThemedDialog.Confirm(Host.Window, L.T("Удаление программ", "Remove programs"), msg, L.T("Удалить", "Remove"), "@trash", true)) return;

            uninstalling = true;
            stopRequested = false;
            foreach (var a in queue) { a.StatusText = L.T("В очереди", "Queued"); a.Failed = false; UpdateRow(a); }
            UpdateButtons();
            var task = queueTask = Host.BeginTask(L.T("Удаление программ…", "Removing programs…"), queue.Count + 1, 25000, () => { stopRequested = true; return true; });
            var all = apps.ToList();

            var th = new Thread(() =>
            {
                var removed = new List<InstalledApp>();
                var failed = new List<InstalledApp>();
                var unfinished = new List<InstalledApp>();   // the uninstaller still runs (stopped or timed out): neither removed nor failed
                var leftovers = new List<Leftover>();
                var notes = new List<string>();              // what is to be said though the app went
                try
                {
                    int at = 0;
                    foreach (var a in queue)
                    {
                        if (stopRequested) break;
                        var app = a;
                        task.Stage(at++, L.T("Удаление: ", "Removing: ") + app.Name + (queue.Count > 1 ? " (" + at + L.T(" из ", " of ") + queue.Count + ")" : ""), app.CanQuiet ? 15000 : 60000);
                        Post(() => { app.StatusText = L.T("Удаление…", "Removing…"); UpdateRow(app); });
                        UninstallOutcome outcome;
                        string reason = null;
                        try
                        {
                            if (app.Kind == AppKind.Store)
                            {
                                string note = StoreApps.Uninstall(app, pc => Post(() => { if (app.StatusText.Length > 0 && pc > 0 && pc < 100) { app.StatusText = L.T("Удаление… ", "Removing… ") + pc + " %"; UpdateRow(app); } }), () => stopRequested);
                                if (note != null) lock (notes) notes.Add(L.Quote(app.Name) + " " + note);
                                outcome = UninstallOutcome.Removed;
                            }
                            else outcome = Win32Apps.Uninstall(app, () => stopRequested, out reason);
                        }
                        catch (OperationCanceledException) { outcome = UninstallOutcome.StillRunning; }
                        catch (Exception ex) { outcome = UninstallOutcome.Failed; reason = ex.Message; }
                        if (outcome == UninstallOutcome.Removed) removed.Add(app);
                        else if (outcome == UninstallOutcome.StillRunning) unfinished.Add(app);
                        else failed.Add(app);
                        var o = outcome;
                        string why = reason;
                        Post(() => AfterOne(app, o, why));
                    }
                    task.Stage(queue.Count, L.T("Поиск остатков…", "Looking for leftovers…"), 5000);
                    // Leftovers are looked for only after the uninstallers are done with their files.
                    var keep = Keep.From(all.Where(x => !removed.Contains(x) && x.Kind == AppKind.Win32));
                    using (UserHives.LoadAll())
                        foreach (var a in removed)
                        {
                            try { leftovers.AddRange(ForceUninstall.After(a, keep)); } catch { }
                        }
                }
                catch { }
                Post(() => QueueDone(queue, removed, failed, leftovers, notes));
            }) { IsBackground = true };
            th.SetApartmentState(ApartmentState.STA);
            th.Start();
        }

        void AfterOne(InstalledApp a, UninstallOutcome outcome, string reason)
        {
            var row = RowOf(a);
            if (outcome == UninstallOutcome.StillRunning)
            {
                // Stopped, or the uninstaller is still open: it is not known yet whether it went.
                a.StatusText = L.T("Деинсталлятор ещё работает — обновите список, когда он закончит", "The uninstaller is still running — refresh the list when it finishes");
                UpdateRow(a);
                return;
            }
            if (outcome == UninstallOutcome.Removed)
            {
                a.Checked = false;
                if (a.Kind == AppKind.Store && a.Everyone && a.UserSid != null)
                {
                    // For one person only: the others still have it.
                    var whole = apps.Find(x => x.Kind == AppKind.Store && x.PackageFamilyName == a.PackageFamilyName);
                    if (whole == null) return;
                    whole.Users.RemoveAll(u => string.Equals(u, a.UserSid, StringComparison.OrdinalIgnoreCase));
                    UpdateRow(whole);
                    return;
                }
                apps.Remove(a);
                if (row != null) lv.FadeOutAndRemove(new List<ListViewItem> { row }, () => Host.UpdateStatus());
            }
            else
            {
                a.Failed = true;
                a.StatusText = L.T("Не удалено", "Not removed") + (string.IsNullOrEmpty(reason) ? "" : ": " + reason);
                UpdateRow(a);
                if (row != null) lv.Flash(new[] { row }, Theme.Current.Danger);
            }
        }

        void QueueDone(List<InstalledApp> queue, List<InstalledApp> removed, List<InstalledApp> failed, List<Leftover> leftovers, List<string> notes)
        {
            uninstalling = false;
            if (stopRequested) queueTask.Stopped();
            Host.EndTask(queueTask, failed.Count == 0);
            queueTask = null;
            foreach (var a in queue.Where(x => !removed.Contains(x) && !failed.Contains(x)))
            {
                a.StatusText = "";
                UpdateRow(a);
            }
            UpdateButtons();
            if (removed.Count > 0)
                History.Add(HistoryKind.Apps, removed.Where(a => a.Size > 0).Sum(a => a.Size), string.Join(", ", removed.Select(a => a.Name)));

            if (removed.Count > 0 || failed.Count > 0)
            {
                string text = removed.Count == 1 ? L.Quote(removed[0].Name) + L.T(" удалена", " removed") : L.T("Удалено программ: ", "Programs removed: ") + removed.Count;
                if (failed.Count > 0)
                    text += failed.Count == 1 && !string.IsNullOrEmpty(failed[0].StatusText)
                        ? " · " + L.Quote(failed[0].Name) + ": " + failed[0].StatusText
                        : L.T(" · не удалось: ", " · failed: ") + failed.Count;
                if (notes.Count > 0) text += " · " + string.Join(" · ", notes);
                Host.ShowToast(text, failed.Count > 0 ? (removed.Count > 0 ? ToastKind.Info : ToastKind.Error) : notes.Count > 0 ? ToastKind.Info : ToastKind.Success);
            }

            // What the uninstallers could not remove can be removed by force, together with the leftovers.
            var stuck = failed.Where(a => a.Kind == AppKind.Win32).ToList();
            if (stuck.Count > 0)
            {
                string names = string.Join(", ", stuck.Take(3).Select(a => L.Quote(a.Name))) + (stuck.Count > 3 ? " (+" + (stuck.Count - 3) + ")" : "");
                if (ThemedDialog.Confirm(Host.Window, L.T("Программа не удалилась", "A program was not removed"),
                        L.T("Штатно не удалось удалить: " + names + ".\n\nУдалить принудительно? Wisp Cleaner найдёт папку программы, её службы, задачи, ярлыки, автозапуск и записи реестра и покажет список перед удалением.",
                            "Could not uninstall: " + names + ".\n\nForce the removal? Wisp Cleaner finds the program's folder, services, tasks, shortcuts, autostart and registry entries and shows the list before removing."),
                        L.T("Найти и удалить", "Find and remove"), "@bolt", true))
                {
                    ScanForce(stuck, leftovers);
                    return;
                }
            }
            if (leftovers.Count > 0) ShowLeftovers(leftovers, null);
        }

        // ---------- forced removal ----------

        void DoForce(List<InstalledApp> targets)
        {
            if (uninstalling || loading || !Host.CanStartOperation()) return;
            var list = targets.Where(a => a.Kind == AppKind.Win32).ToList();
            if (list.Count == 0)
            {
                Host.ShowToast(L.T("Принудительное удаление — для классических программ. Приложения Microsoft Store удаляются обычным способом.",
                                   "Forced removal is for desktop programs. Microsoft Store apps are removed the usual way."), ToastKind.Info);
                return;
            }
            string what = list.Count == 1 ? L.Quote(list[0].Name) : L.T("выбранных программ (" + list.Count + ")", "the selected programs (" + list.Count + ")");
            string msg = L.T("Принудительное удаление " + what + " — без " + (list.Count == 1 ? "её" : "их") + " деинсталлятора.\n\nWisp Cleaner найдёт папку программы, её данные, службы, задачи планировщика, ярлыки, автозапуск и записи реестра и покажет список: удалено будет только отмеченное. Процессы программы будут завершены, папки уйдут в Корзину, записи реестра сохранятся в резервную копию.",
                             "Forced removal of " + what + " — without " + (list.Count == 1 ? "its" : "their") + " uninstaller.\n\nWisp Cleaner finds the program's folder, data, services, scheduled tasks, shortcuts, autostart and registry entries and shows the list: only the ticked items are removed. The program's processes are ended, folders go to the Recycle Bin, registry entries are backed up.");
            if (!ThemedDialog.Confirm(Host.Window, L.T("Принудительное удаление", "Forced removal"), msg, L.T("Найти", "Find"), "@bolt", true)) return;
            ScanForce(list, new List<Leftover>());
        }

        /// <summary>Collects everything of the programs in the background, then shows it together with other leftovers.</summary>
        void ScanForce(List<InstalledApp> list, List<Leftover> extra)
        {
            uninstalling = true;
            foreach (var a in list) { a.StatusText = L.T("Поиск следов…", "Looking for traces…"); a.Failed = false; UpdateRow(a); }
            UpdateButtons();
            stopRequested = false;
            var task = Host.BeginTask(L.T("Поиск всего, что связано с программой…", "Looking for everything of the program…"), list.Count, 12000, () => stopRequested = true);
            var keep = Keep.From(apps.Where(a => !list.Contains(a) && a.Kind == AppKind.Win32).ToList());
            var th = new Thread(() =>
            {
                var found = new List<Leftover>();
                string error = null;
                try
                {
                    int at = 0;
                    using (UserHives.LoadAll())   // every user's registry, signed in or not
                        foreach (var a in list)
                        {
                            if (stopRequested) break;
                            task.Stage(at++, L.T("Поиск следов: ", "Looking for traces: ") + a.Name);
                            try { found.AddRange(ForceUninstall.Scan(a, keep)); }
                            catch (Exception ex) { error = ex.Message; }
                        }
                }
                catch (Exception ex) { error = ex.Message; }
                var paths = new HashSet<string>(found.Select(f => f.Kind + "|" + f.Path + "|" + f.ValueName), StringComparer.OrdinalIgnoreCase);
                found.AddRange(extra.Where(x => !paths.Contains(x.Kind + "|" + x.Path + "|" + x.ValueName)));
                Post(() =>
                {
                    uninstalling = false;
                    bool stopped = stopRequested;
                    if (stopped) task.Stopped();
                    Host.EndTask(task, error == null);
                    foreach (var a in list) { a.StatusText = ""; UpdateRow(a); }
                    UpdateButtons();
                    if (stopped) return;   // half a list would remove half a program
                    if (error != null) Host.ShowToast(L.T("Поиск прошёл не полностью: ", "The search was not complete: ") + error, ToastKind.Error);
                    if (found.Count == 0)
                    {
                        Host.ShowToast(L.T("Ничего от этой программы не найдено", "Nothing of this program was found"), ToastKind.Info);
                        return;
                    }
                    ShowLeftovers(found, list);
                });
            }) { IsBackground = true };
            th.SetApartmentState(ApartmentState.STA);
            th.Start();
        }

        /// <summary>
        /// Lets the user review and remove leftovers; forced lists the programs being removed by force,
        /// whose rows go away once their entry is gone.
        /// </summary>
        void ShowLeftovers(List<Leftover> items, List<InstalledApp> forced)
        {
            bool force = forced != null && forced.Count > 0;
            string title = force ? L.T("Принудительное удаление", "Forced removal") : L.T("Остатки удалённых программ", "Leftovers of removed programs");
            string head = force
                ? L.T("Найдено всё, что связано с программой. Отмеченное будет удалено: процессы программы завершатся, папки и ярлыки уйдут в Корзину, службы и задачи будут удалены, записи реестра — с резервной копией. Неотмеченное — то, в чём нет уверенности: проверьте сами.",
                      "Everything related to the program was found. The ticked items are removed: the program's processes are ended, folders and shortcuts go to the Recycle Bin, services and tasks are deleted, registry entries are backed up. Unticked items are uncertain: check them yourself.")
                : L.T("Эти папки и разделы реестра остались после удаления. Отмеченное будет убрано: папки — в Корзину, разделы реестра — с резервной копией.",
                      "These folders and registry keys were left behind. The ticked ones are removed: folders to the Recycle Bin, registry keys with a backup copy.");
            LeftoversForm.ShowFor(Host.Window, Host, title, head, L.T("Программа", "Program"), items, HistoryKind.Apps,
                force ? L.T("Принудительно: ", "Forced: ") + string.Join(", ", forced.Select(a => a.Name)) : L.T("Остатки: ", "Leftovers: "),
                RemovalStarted,
                () =>
                {
                    if (!force) { RemovalDone(); return; }
                    // The rows of programs whose entry is gone fade out; the rest stay.
                    var th = new Thread(() =>
                    {
                        var gone = forced.Where(a => !a.StillInstalled()).ToList();
                        Post(() =>
                        {
                            foreach (var a in gone) AfterOne(a, UninstallOutcome.Removed, null);
                            RemovalDone();
                        });
                    }) { IsBackground = true };
                    th.Start();
                });
        }

        /// <summary>While a removal runs nothing else may start (another removal, a refresh, the registry clean-up).</summary>
        void RemovalStarted()
        {
            uninstalling = true;
            UpdateButtons();
        }

        void RemovalDone()
        {
            uninstalling = false;
            UpdateButtons();
            Host.UpdateStatus();
        }

        /// <summary>
        /// Brings back the entry Wisp Cleaner removed earlier for a program that is still there, so it can be
        /// removed the proper way — by its own uninstaller.
        /// </summary>
        void RestoreEntry(InstalledApp a)
        {
            if (a == null || a.BackupReg == null || uninstalling || !Host.CanStartOperation()) return;
            if (!ThemedDialog.Confirm(Host.Window, L.T("Вернуть запись", "Bring the entry back"),
                    L.T("Вернуть " + L.Quote(a.Name) + " в список программ из резервной копии?\n" + a.BackupReg +
                        "\n\nПосле этого программу можно удалить штатно — её собственным деинсталлятором (кнопка «Удалить»).",
                        "Bring " + L.Quote(a.Name) + " back to the programs list from the backup?\n" + a.BackupReg +
                        "\n\nThen the program can be removed the proper way — by its own uninstaller (the Remove button)."),
                    L.T("Вернуть", "Bring back"), "@undo", false)) return;
            RemovalStarted();
            var task = Host.BeginTask(L.T("Возвращаем запись…", "Bringing the entry back…"), 1, 3000);
            var th = new Thread(() =>
            {
                string error;
                bool ok;
                try { ok = OrphanApps.Restore(a, out error); }
                catch (Exception ex) { ok = false; error = ex.Message; }
                Post(() =>
                {
                    Host.EndTask(task, ok);
                    RemovalDone();
                    if (ok)
                    {
                        Host.ShowToast(L.Quote(a.Name) + L.T(" снова в списке программ", " is in the programs list again"), ToastKind.Success);
                        RefreshData();
                    }
                    else Host.ShowToast(L.T("Не удалось вернуть запись: ", "Could not bring the entry back: ") + error, ToastKind.Error);
                });
            }) { IsBackground = true };
            th.Start();
        }

        /// <summary>Removes only the "Apps &amp; features" entry (backed up): for entries of programs that are long gone.</summary>
        void RemoveEntry(InstalledApp a)
        {
            if (a == null || a.Kind != AppKind.Win32 || uninstalling || !Host.CanStartOperation()) return;
            if (!ThemedDialog.Confirm(Host.Window, L.T("Убрать запись", "Remove the entry"),
                    L.T("Убрать " + L.Quote(a.Name) + " из списка программ? Сама программа и её файлы не удаляются — только запись в реестре:\n" + a.RegistryPath + "\n\nРезервная копия записи сохранится в папке резервных копий.",
                        "Remove " + L.Quote(a.Name) + " from the programs list? The program and its files stay — only the registry entry goes:\n" + a.RegistryPath + "\n\nA backup of the entry is kept in the backup folder."),
                    L.T("Убрать", "Remove"), "@close", true)) return;
            var entry = new Leftover { Kind = LeftoverKind.RegKey, Hive = a.Hive, View = a.View, SubKey = a.KeyPath + "\\" + a.KeyName, Path = a.RegistryPath, Checked = true };
            RemovalStarted();
            var task = Host.BeginTask(L.T("Убираем запись…", "Removing the entry…"), 1, 3000);
            // reg.exe export can take a while: not on the window's thread.
            var th = new Thread(() =>
            {
                RemoveResult r;
                try { r = LeftoverRemover.Remove(new List<Leftover> { entry }); }
                catch (Exception ex) { r = new RemoveResult(); r.Errors.Add(ex.Message); }
                Post(() =>
                {
                    Host.EndTask(task, r.Errors.Count == 0);
                    if (r.Errors.Count > 0) Host.ShowToast(L.T("Не удалось убрать запись: ", "Could not remove the entry: ") + r.Errors[0], ToastKind.Error);
                    else
                    {
                        AfterOne(a, UninstallOutcome.Removed, null);
                        Host.ShowToast(L.Quote(a.Name) + L.T(" убрана из списка", " removed from the list"), ToastKind.Success);
                    }
                    RemovalDone();
                });
            }) { IsBackground = false };
            th.Start();
        }

        // ---------- registry clean-up ----------

        void DoRegistryClean()
        {
            if (uninstalling || loading || !Host.CanStartOperation()) return;
            uninstalling = true;
            stopRequested = false;
            UpdateButtons();
            var task = Host.BeginTask(L.T("Проверка реестра…", "Checking the registry…"), 1, 8000, () => stopRequested = true);
            var th = new Thread(() =>
            {
                var found = new List<Leftover>();
                string error = null;
                try { found = RegistryCleaner.Scan(() => stopRequested); }
                catch (Exception ex) { error = ex.Message; }
                Post(() =>
                {
                    uninstalling = false;
                    bool stopped = stopRequested;
                    if (stopped) task.Stopped();
                    Host.EndTask(task, error == null);
                    UpdateButtons();
                    if (stopped) return;
                    if (error != null) { Host.ShowToast(L.T("Реестр не удалось проверить: ", "The registry could not be checked: ") + error, ToastKind.Error); return; }
                    if (found.Count == 0)
                    {
                        Host.ShowToast(L.T("Реестр в порядке: ссылок на удалённые файлы не найдено", "The registry is fine: no entries point at deleted files"), ToastKind.Success);
                        return;
                    }
                    LeftoversForm.ShowFor(Host.Window, Host, L.T("Чистка реестра", "Registry clean-up"),
                        L.T("Эти записи реестра ссылаются на файлы и папки, которых больше нет на диске. Отмеченное будет удалено; перед удалением всё сохраняется в резервную копию (.reg — двойной щелчок вернёт запись).",
                            "These registry entries point at files and folders that no longer exist. The ticked ones are removed; everything is backed up first (.reg — double-click to bring an entry back)."),
                        L.T("Ссылается на", "Points at"), found, HistoryKind.Apps, L.T("Чистка реестра: ", "Registry clean-up: "),
                        RemovalStarted,
                        () =>
                        {
                            RemovalDone();
                            if (found.Any(f => f.Checked && f.Kind == LeftoverKind.RegKey && f.SubKey.IndexOf(@"\Uninstall\", StringComparison.OrdinalIgnoreCase) >= 0)) RefreshData();
                        });
                });
            }) { IsBackground = true };
            th.Start();
        }
    }

    /// <summary>
    /// A list of things to remove — leftovers of removed programs, a forced removal or registry entries —
    /// with ticks; removal runs in the background and ends with a toast.
    /// </summary>
    class LeftoversForm : ThemedWindow
    {
        readonly ThemedListView lv = new ThemedListView();
        readonly FlatButton btnRemove;

        LeftoversForm(string title, string headText, string detailHeader, List<Leftover> items) : base(title, new Size(Theme.S(960), Theme.S(540)))
        {
            var head = new SmoothLabel
            {
                Dock = DockStyle.Top, Height = S(64), ForeColor = Theme.Current.Text, BackColor = Theme.Current.Bg, Font = Theme.UiFont, UseMnemonic = false, Text = headText,
            };
            var frame = new ListFrame { Dock = DockStyle.Fill, BackColor = Theme.Current.Surface };
            lv.Dock = DockStyle.Fill;
            lv.CheckBoxesEx = true;
            // Registry-only lists (the registry clean-up) have nothing to measure: no size column there.
            Func<Leftover, bool> sized = l => l.Kind == LeftoverKind.Folder || l.Kind == LeftoverKind.File;
            bool sizes = items.Any(sized);
            lv.Columns.Add(L.T("Расположение", "Location"), S(440));
            lv.Columns.Add(L.T("Что это", "What it is"), S(190));
            if (sizes) lv.Columns.Add(L.T("Размер", "Size"), S(90));
            lv.Columns.Add(detailHeader, S(180));
            lv.ColumnWeights = sizes ? new[] { 0.46f, 0.22f, 0.1f, 0.22f } : new[] { 0.42f, 0.24f, 0.34f };
            lv.ColumnMins = sizes ? new[] { 220, 120, 72, 120 } : new[] { 220, 120, 160 };
            lv.Numeric = sizes ? new[] { false, false, true, false } : new[] { false, false, false };
            lv.ListViewItemSorter = null;
            foreach (var l in items.OrderBy(i => i.App, StringComparer.CurrentCultureIgnoreCase).ThenBy(i => (int)i.Kind))
            {
                var cells = sizes ? new[] { l.Path, l.Reason, sized(l) ? L.Size(l.Size) : "", l.App } : new[] { l.Path, l.Reason, l.App };
                l.SizeColumn = sizes ? 2 : -1;
                lv.Items.Add(new ListViewItem(cells) { Tag = l });
            }
            lv.CheckChanged += (s, e) => btnRemove.Enabled = items.Any(i => i.Checked);
            frame.Controls.Add(lv);
            Body.Controls.Add(frame);
            Body.Controls.Add(head);
            head.FitHeight();
            AddButton(L.T("Оставить", "Keep"), "", ButtonKind.Normal, DialogResult.Cancel);
            btnRemove = AddButton(L.T("Убрать отмеченное", "Remove ticked"), "@trash", ButtonKind.Primary, DialogResult.OK);
            btnRemove.Enabled = items.Any(i => i.Checked);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            lv.Refit();
        }

        /// <summary>
        /// Shows the list; on "Remove" asks about programs that would be closed, then removes in the background.
        /// started runs when the removal begins, done when it has ended (neither when the user keeps everything).
        /// </summary>
        public static void ShowFor(Form owner, IHost host, string title, string headText, string detailHeader, List<Leftover> items,
                                   HistoryKind kind, string historyPrefix, Action started, Action done)
        {
            List<Leftover> chosen;
            using (var f = new LeftoversForm(title, headText, detailHeader, items))
            {
                if (f.ShowDialog(owner) != DialogResult.OK) return;
                chosen = items.Where(i => i.Checked).ToList();
            }
            if (chosen.Count == 0) return;
            // A program that defends itself (antivirus self-defense) cannot be removed by force at all: tried
            // anyway, it would lose its entry and keep running. Nothing is touched then.
            var guarded = LeftoverRemover.ProtectedParts(items, chosen);
            if (guarded.Count > 0)
            {
                ThemedDialog.Info(owner, L.T("Программа защищена от удаления", "The program protects itself"),
                    L.T("Windows не даёт остановить эти части программы даже администратору — так работает самозащита антивирусов:\n\n",
                        "Windows does not let even an administrator stop these parts of the program — this is how antivirus self-defense works:\n\n") +
                    string.Join("\n", guarded.Take(12)) +
                    L.T("\n\nПринудительное удаление здесь бессильно, поэтому ничего не тронуто. Удалите программу штатно — кнопкой «Удалить» " +
                        "(если записи в списке нет, сначала «Вернуть запись в список программ» в меню строки); если она просит, отключите " +
                        "самозащиту в её настройках. Либо воспользуйтесь утилитой удаления от производителя (для Kaspersky — kavremover).",
                        "\n\nForced removal cannot help here, so nothing was touched. Remove the program the proper way — with the Remove button " +
                        "(if it has no entry in the list, first use \"Bring the entry back to the programs list\" in its row's menu); if it asks, " +
                        "turn its self-defense off in its settings. Or use the vendor's removal tool (for Kaspersky: kavremover)."), true);
                return;
            }
            var running = LeftoverRemover.RunningUnder(chosen);
            if (running.Count > 0 && !ThemedDialog.Confirm(owner, L.T("Программы будут закрыты", "Programs will be closed"),
                    L.T("Из удаляемых папок сейчас запущено — несохранённая работа в них пропадёт:\n\n", "These run from the folders being removed — unsaved work in them is lost:\n\n") +
                    string.Join("\n", running.Take(30)) + (running.Count > 30 ? "\n…" : ""),
                    L.T("Закрыть и удалить", "Close and remove"), "@trash", true)) return;
            if (started != null) started();
            var task = host.BeginTask(L.T("Удаление отмеченного…", "Removing what is ticked…"), 1, 3000 + chosen.Count * 400);
            var th = new Thread(() =>
            {
                RemoveResult r;
                try { r = LeftoverRemover.Remove(chosen); }
                catch (Exception ex)
                {
                    r = new RemoveResult();
                    r.Errors.Add(ex.Message);
                }
                Action finish = () =>
                {
                    host.EndTask(task, r.Errors.Count == 0);
                    if (r.Done > 0)
                        History.Add(kind, r.Freed, historyPrefix.EndsWith(": ")
                            ? historyPrefix + string.Join(", ", chosen.Select(c => c.Path).Take(20)) + (chosen.Count > 20 ? " …" : "")
                            : historyPrefix + L.T(" (убрано: ", " (removed: ") + r.Done + ")");
                    string text;
                    if (r.Errors.Count > 0)
                        text = L.T("Убрано: ", "Removed: ") + r.Done + L.T(" · не удалось: ", " · failed: ") + r.Errors.Count;
                    else
                        text = L.T("Убрано: ", "Removed: ") + r.Done + (r.Freed > 0 ? " · " + L.Size(r.Freed) : "");
                    if (r.Reboot > 0) text += L.T(" · остальное удалится после перезагрузки", " · the rest goes after a restart");
                    host.ShowToast(text, r.Errors.Count > 0 ? (r.Done > 0 ? ToastKind.Info : ToastKind.Error) : ToastKind.Success);
                    if (done != null) done();
                    // Every item was looked up again after the removal: what is still there is listed with the reason.
                    if (r.Errors.Count > 0)
                        ThemedDialog.Info(owner, L.T("Удалено не всё", "Not everything was removed"),
                            L.T("Удалено: " + r.Done + ". Осталось на месте: " + r.Errors.Count + ".\n\n", "Removed: " + r.Done + ". Still there: " + r.Errors.Count + ".\n\n") +
                            string.Join("\n", r.Errors.Take(15)) + (r.Errors.Count > 15 ? "\n…" : "") +
                            (r.Reboot > 0 ? L.T("\n\nЗанятые файлы (" + r.Reboot + ") удалятся после перезагрузки — при следующем запуске Wisp Cleaner проверит, что они удалились.",
                                                 "\n\nFiles in use (" + r.Reboot + ") go after a restart — Wisp Cleaner checks at its next start that they did.") : ""), true);
                    else if (r.Reboot > 0)
                        ThemedDialog.Info(owner, L.T("Нужна перезагрузка", "A restart is needed"),
                            L.T("Часть файлов занята другими программами (" + r.Reboot + ") и удалится при перезагрузке. При следующем запуске Wisp Cleaner проверит, что они действительно удалились.",
                                "Some files are in use by other programs (" + r.Reboot + ") and go at the restart. At its next start Wisp Cleaner checks that they really did."), false);
                };
                try { owner.BeginInvoke(finish); } catch (InvalidOperationException) { }
            }) { IsBackground = false };   // closing the window does not cut a removal in half
            th.SetApartmentState(ApartmentState.STA);
            th.Start();
        }
    }
}
