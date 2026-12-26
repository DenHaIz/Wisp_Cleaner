using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace Wisp
{
    /// <summary>
    /// Files looked through by hand: the largest ones, duplicates, and which folders take the space.
    /// Deletion always goes to the Recycle Bin.
    /// </summary>
    class FilesPage : Page
    {
        const int Large = 0, Dup = 1, Folders = 2;
        /// <summary>As many files of one folder are listed in "Folders" (a folder with a hundred thousand would only be scrolled).</summary>
        const int MaxFiles = 1000;

        /// <summary>What a mode has found; it stays while another mode is looked at.</summary>
        class Found
        {
            public List<FileItem> Items = new List<FileItem>();
            public bool Scanned;
            public long Min;
            public string Root = "";
        }

        readonly Panel toolbar = new BufferedPanel(), actions = new BufferedPanel(), listHost = new ListFrame(), content = new BufferedPanel();
        readonly Segmented mode, threshold;
        readonly FlatButton btnFolder, btnScan, btnUp, btnInto, btnMarkCopies, btnClear, btnShow, btnDelete;
        readonly StatusText summary = new StatusText();
        readonly ThemedListView lv = new ThemedListView();
        readonly SoftTip tip = new SoftTip();
        readonly ContextMenuStrip menu = new ContextMenuStrip();
        readonly ToolStripMenuItem miOpen, miShow, miCopy, miExclude;
        readonly System.Collections.IComparer sorter;
        static readonly long[] Thresholds = { 100L << 20, 500L << 20, 1L << 30 };

        readonly Found[] results = { new Found(), new Found(), new Found() };
        string folder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        /// <summary>"Folders": the one that is open, and how many could not be read.</summary>
        FolderNode node;
        int denied, openRun;
        bool scanning, deleting;
        volatile bool cancel;

        public FilesPage(IHost host) : base(host)
        {
            toolbar.Dock = DockStyle.Top;
            toolbar.Height = S(60);
            mode = new Segmented(new[] { "", "", "" }, new[] { "@report", "@copy", "@folder" }, 0);
            mode.SelectedIndexChanged += (s, e) =>
            {
                openRun++;
                threshold.Visible = mode.SelectedIndex == Large;
                Transition.Through(listHost, Render, mode.Side, true);
                UpdateButtons();
            };
            threshold = new Segmented(new[] { "", "", "" }, new[] { "", "", "" }, 0);
            threshold.SelectedIndexChanged += (s, e) =>
            {
                if (!results[Large].Scanned) return;
                // Everything above a higher limit is in the list already; a lower one needs a new look.
                if (Thresholds[threshold.SelectedIndex] >= results[Large].Min) { Transition.Through(listHost, Render, threshold.Side, true); UpdateButtons(); }
                else Scan();
            };
            btnFolder = Button("@open");
            btnFolder.Click += (s, e) => PickFolder();
            btnScan = Button("@search", ButtonKind.Primary);
            btnScan.Click += (s, e) => Scan();
            foreach (Control c in new Control[] { mode, btnFolder, threshold, btnScan }) toolbar.Controls.Add(c);
            toolbar.Resize += (s, e) => LayoutToolbar();

            actions.Dock = DockStyle.Bottom;
            actions.Height = S(56);
            btnUp = Button("@back");
            btnUp.Click += (s, e) => Up();
            btnInto = Button("@folder");
            btnInto.Click += (s, e) => Into();
            btnMarkCopies = Button("@copy");
            btnMarkCopies.Click += (s, e) => MarkCopies();
            btnShow = Button("@open");
            btnShow.Click += (s, e) => ShowInExplorer();
            btnClear = Button("@close", ButtonKind.Ghost);
            btnClear.Click += (s, e) => { lv.SetAllChecked(false); UpdateButtons(); };
            btnDelete = Button("@trash", ButtonKind.Danger);
            btnDelete.Click += (s, e) => DoDelete();
            Reserve(btnDelete, "Удалить в Корзину", "Move to Recycle Bin", " (888)");
            foreach (Control c in new Control[] { btnUp, btnInto, btnMarkCopies, btnShow, btnClear, summary, btnDelete }) actions.Controls.Add(c);
            actions.Resize += (s, e) => LayoutActions();

            lv.CheckBoxesEx = true;
            lv.DefaultGlyph = "@file";
            lv.SortColumn = 1;
            lv.SortDesc = true;
            sorter = lv.ListViewItemSorter;
            lv.CheckChanged += (s, e) => UpdateButtons();
            lv.SelectedIndexChanged += (s, e) => SelectionChanged();
            // (A double click opens nothing: the button and the right-click menu do.)
            lv.KeyDown += (s, e) =>
            {
                if (mode.SelectedIndex != Folders) return;
                if (e.KeyCode == Keys.Back) Up(); else if (e.KeyCode == Keys.Enter) Into(); else return;
                e.Handled = true;
            };
            lv.MouseUp += (s, e) =>
            {
                if (e.Button != MouseButtons.Right) return;
                var it = lv.GetItemAt(e.X, e.Y);
                if (it == null || ((FileItem)it.Tag).IsHeader) return;
                it.Selected = true;
                it.Focused = true;
                ShowMenu(e.Location);
            };
            lv.KeyUp += (s, e) =>
            {
                if (e.KeyCode != Keys.Apps && !(e.KeyCode == Keys.F10 && e.Shift)) return;
                if (Selected() != null) ShowMenu(new Point(S(40), lv.FocusedItem != null ? lv.FocusedItem.Bounds.Bottom : S(60)));
                e.Handled = true;
            };
            foreach (int w in new[] { 340, 100, 150, 400 }) lv.Columns.Add("", S(w));
            lv.Dock = DockStyle.Fill;
            miOpen = MenuItem("@folder", (s, e) => Into());
            miShow = MenuItem("@open", (s, e) => ShowInExplorer());
            miCopy = MenuItem("@copy", (s, e) => CopyPath());
            miExclude = MenuItem("@shield", (s, e) => Exclude());

            listHost.Dock = DockStyle.Fill;
            listHost.Controls.Add(lv);
            content.Dock = DockStyle.Fill;
            content.Padding = new Padding(S(16), 0, S(16), 0);
            content.Controls.Add(listHost);
            Controls.Add(content);
            Controls.Add(actions);
            Controls.Add(toolbar);
        }

        ToolStripMenuItem MenuItem(string glyph, EventHandler click)
        {
            var mi = new ToolStripMenuItem { Tag = glyph };
            mi.Click += click;
            menu.Items.Add(mi);
            return mi;
        }

        public override void ApplyTheme()
        {
            base.ApplyTheme();
            foreach (Control c in Controls) c.BackColor = Theme.Current.Bg;
            listHost.BackColor = Theme.Current.Surface;
            lv.ApplyTheme();
        }

        public override void ApplyLanguage()
        {
            mode.SetTexts(new[] { L.T("Большие файлы", "Large files"), L.T("Дубликаты", "Duplicates"), L.T("Папки", "Folders") });
            threshold.SetTexts(new[] { L.T("от 100 МБ", "100 MB+"), L.T("от 500 МБ", "500 MB+"), L.T("от 1 ГБ", "1 GB+") });
            SetButton(btnUp, L.T("Назад", "Back"));
            SetButton(btnInto, L.T("Войти в папку", "Go into the folder"));
            tip.SetToolTip(btnInto, L.T("Показать, что занимает место в выделенной папке (Enter)", "Show what takes the space in the marked folder (Enter)"));
            SetButton(btnMarkCopies, L.T("Отметить копии", "Tick copies"));
            SetButton(btnClear, L.T("Снять отметки", "Clear ticks"));
            SetButton(btnShow, L.T("Показать в проводнике", "Show in Explorer"));
            SetButton(btnScan, L.T("Найти", "Find"));
            tip.SetToolTip(btnMarkCopies, L.T("В каждой группе останется самый новый файл", "The newest file of every group stays"));
            tip.SetToolTip(btnUp, L.T("В папку выше (Backspace)", "To the folder above (Backspace)"));
            miOpen.Text = L.T("Войти в папку", "Go into the folder");
            miShow.Text = L.T("Показать в проводнике", "Show in Explorer");
            miCopy.Text = L.T("Копировать путь", "Copy the path");
            miExclude.Text = L.T("Не трогать эту папку", "Leave this folder alone");
            Render();
            UpdateButtons();
            LayoutToolbar();
        }

        public override void ApplyScale()
        {
            toolbar.Height = S(60);
            actions.Height = S(56);
            content.Padding = new Padding(S(16), 0, S(16), 0);
            LayoutToolbar();
            LayoutActions();
        }

        /// <summary>smooth: something in it changed, not the window.</summary>
        void LayoutToolbar(bool smooth = false)
        {
            int x = S(16), y = (toolbar.Height - S(Theme.ControlH)) / 2;
            // Narrow window: the path gets shorter, then only the sign stays (its note has the whole of it).
            string tail = Path.GetFileName(folder.TrimEnd('\\'));
            if (tail.Length == 0) tail = folder;
            // (The room of the size filter is kept in every mode: changing the mode moves nothing here.)
            int room = toolbar.Width - x - mode.Width - S(16) - S(8) - threshold.Width - S(8) - btnScan.Width - S(16);
            string text = new[] { Short(folder, 40), Short(tail, 18), "" }.First(t => t.Length == 0 || btnFolder.WidthFor(t) <= room);
            btnFolder.Text = text;
            tip.SetToolTip(btnFolder, folder, L.T("Где искать", "Where to look"));
            mode.Location = new Point(x, y);
            x = mode.Right + S(16);
            Glide.To(btnFolder, new Rectangle(x, y, btnFolder.WidthFor(text), btnFolder.Height), smooth);
            x += btnFolder.WidthFor(text) + S(8);
            Glide.To(btnScan, new Rectangle(x, y, btnScan.Width, btnScan.Height), smooth);
            x += btnScan.Width + S(8);
            Glide.To(threshold, new Rectangle(x, y, threshold.Width, threshold.Height), smooth);
        }

        static string Short(string p, int max)
        {
            return p.Length <= max ? p : p.Substring(0, 3) + "…" + p.Substring(p.Length - (max - 4));
        }

        void LayoutActions(bool smooth = false)
        {
            int y = (actions.Height - S(Theme.ControlH)) / 2, x = S(16);
            btnDelete.Location = new Point(actions.Width - btnDelete.Width - S(16), y);
            string clear = L.T("Снять отметки", "Clear ticks"), show = L.T("Показать в проводнике", "Show in Explorer"), into = L.T("Войти в папку", "Go into the folder");
            // Which buttons there are, and how wide, depends on the mode alone, and the one every mode has comes first. "Clear
            // ticks" stands at the right, beside what it belongs to, and keeps its place while nothing is ticked: a tick moves
            // nothing. (Asked of Visible, everything would be hidden while the tab is not open.)
            var left = new[] { btnShow, btnUp, btnInto, btnMarkCopies }.Where(b => !hidden.Contains(b)).ToArray();
            bool c1 = true, c2 = true, c3 = true;
            Func<FlatButton, string> says = b => b == btnShow ? (c2 ? show : "") : b == btnInto ? (c3 ? into : "") : b.Text;
            Func<int> need = () => left.Sum(b => b.WidthFor(says(b)) + S(8)) + S(16) + S(190) + btnClear.WidthFor(c1 ? clear : "") + S(8);
            if (need() > btnDelete.Left) c1 = false;
            if (need() > btnDelete.Left) c2 = false;
            if (need() > btnDelete.Left) c3 = false;
            btnClear.Text = c1 ? clear : "";
            btnShow.Text = c2 ? show : "";
            btnInto.Text = c3 ? into : "";
            tip.SetToolTip(btnClear, c1 ? "" : clear);
            tip.SetToolTip(btnShow, c2 ? "" : show);
            int cw = btnClear.WidthFor(btnClear.Text), end = btnDelete.Left - S(8) - cw;
            Glide.To(btnClear, new Rectangle(end, y, cw, btnClear.Height), smooth);
            foreach (var b in left)
            {
                int w = b.WidthFor(b.Text);
                Glide.To(b, new Rectangle(x, y, w, b.Height), smooth);
                x += w + S(8);
            }
            Glide.To(summary, new Rectangle(x + S(4), y, Math.Max(S(10), end - x - S(12)), S(Theme.ControlH)), smooth);
        }

        public override bool Working { get { return deleting; } }

        public override void RefreshData() { if (!scanning && results[mode.SelectedIndex].Scanned) Scan(); }

        void PickFolder()
        {
            string dir = FolderPicker.Pick(Host.Window, L.T("Где искать файлы", "Where to look for files"), folder);
            if (string.IsNullOrEmpty(dir) || scanning) return;
            folder = dir;
            LayoutToolbar(true);
            Scan();
        }

        // ---------- scanning ----------

        void Scan()
        {
            if (scanning || deleting) return;
            if (!Directory.Exists(folder))
            {
                Host.ShowToast(L.T("Папка не найдена: ", "Folder not found: ") + folder, ToastKind.Error);
                return;
            }
            // (Which folders take the space may still be looked at: that deletes nothing.)
            if (mode.SelectedIndex != Folders && FileOps.IsExcluded(folder))
            {
                Host.ShowToast(L.T("Эта папка в исключениях — её файлы не ищем. Список исключений — в меню", "This folder is excluded, its files are not searched. The exclusions are in the menu"), ToastKind.Info);
                return;
            }
            scanning = true;
            cancel = false;
            openRun++;
            int m = mode.SelectedIndex;
            long min = Thresholds[threshold.SelectedIndex];
            string root = folder;
            results[m] = new Found { Root = root, Min = min };
            if (m == Folders) node = null;
            Transition.CrossFade(listHost, Render, 160);
            var task = Host.BeginTask(L.T("Поиск файлов…", "Looking for files…"), 1, 20000, () => cancel = true);
            UpdateButtons();
            var th = new Thread(() =>
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                long last = -1000;
                Action<int> progress = n =>
                {
                    if (sw.ElapsedMilliseconds - last < 200) return;
                    last = sw.ElapsedMilliseconds;
                    task.Say(L.T("Просмотрено файлов: ", "Files checked: ") + n.ToString("N0", L.Culture));
                };
                var found = new List<FileItem>();
                FolderNode top = null;
                int closed = 0;
                string error = null;
                try
                {
                    if (m == Large) found = FileScan.Large(root, min, 500, () => cancel, progress);
                    else if (m == Dup) found = FileScan.Duplicates(root, 1L << 20, () => cancel, progress, t => task.Say(t));
                    else
                    {
                        top = FileScan.Tree(root, () => cancel, progress, out closed);
                        if (top != null) found = FileScan.Inside(top, MaxFiles);
                    }
                }
                catch (Exception ex) { error = ex.Message; }
                Post(() => ScanDone(found, top, closed, m, min, root, task, error));
            }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "files" };
            th.Start();
        }

        void ScanDone(List<FileItem> found, FolderNode top, int closed, int m, long min, string root, Activity task, string error)
        {
            scanning = false;
            bool ok = !cancel && error == null;
            if (cancel) task.Stopped();
            Host.EndTask(task, error == null);
            results[m] = new Found { Root = root, Min = min, Scanned = ok, Items = ok ? found : new List<FileItem>() };
            if (m == Folders) { node = ok ? top : null; denied = closed; }
            Transition.CrossFade(listHost, Render, 240);
            UpdateButtons();
            if (error != null) Host.ShowToast(L.T("Поиск прерван: ", "The search broke off: ") + error, ToastKind.Error);
        }

        /// <summary>Goes into a folder (side 1) or out of one (-1); its files are read aside, a full folder takes a while.</summary>
        void OpenNode(FolderNode to, int side)
        {
            if (scanning || deleting) return;
            int run = ++openRun;
            var from = node;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var list = FileScan.Inside(to, MaxFiles);
                Post(() =>
                {
                    if (run != openRun) return;
                    node = to;
                    results[Folders].Items = list;
                    Transition.Through(listHost, () =>
                    {
                        Render();
                        // Coming back, the folder one was in is the one that is marked.
                        foreach (ListViewItem row in lv.Items)
                            if (side < 0 && ((FileItem)row.Tag).Folder == from) { row.Selected = row.Focused = true; row.EnsureVisible(); break; }
                    }, side, true);
                    UpdateButtons();
                });
            });
        }

        void Into()
        {
            var f = Selected();
            if (f != null && f.Folder != null) OpenNode(f.Folder, 1);
        }

        void SelectionChanged()
        {
            var f = Selected();
            btnShow.Enabled = f != null;
            btnInto.Enabled = f != null && f.Folder != null && !scanning && !deleting;
        }

        void Up()
        {
            if (node != null && node.Parent != null) OpenNode(node.Parent, -1);
        }

        // ---------- the list ----------

        /// <summary>What the list shows now (the size limit may be higher than the one searched with).</summary>
        IEnumerable<FileItem> Shown()
        {
            int m = mode.SelectedIndex;
            if (m != Large) return results[m].Items;
            long min = Thresholds[threshold.SelectedIndex];
            return results[m].Items.Where(i => i.Size >= min);
        }

        void Render()
        {
            int m = mode.SelectedIndex;
            var res = results[m];
            string[] cols = { L.T("Имя", "Name"), L.T("Размер", "Size"), m == Folders ? L.T("Файлов", "Files") : L.T("Изменён", "Modified"), m == Folders ? L.T("Доля", "Share") : L.T("Папка", "Folder") };
            for (int i = 0; i < cols.Length; i++) if (lv.Columns[i].Text != cols[i]) lv.Columns[i].Text = cols[i];
            lv.Numeric = new[] { false, true, true, m == Folders };
            lv.ColumnWeights = m == Folders ? new[] { 0.55f, 0.15f, 0.15f, 0.15f } : new[] { 0.32f, 0.11f, 0.15f, 0.42f };
            lv.ColumnMins = m == Folders ? new[] { 200, 90, 90, 80 } : new[] { 160, 84, 120, 140 };
            lv.SortEnabled = m != Dup;
            lv.BeginUpdate();
            lv.ListViewItemSorter = null;   // (sorted once, after all rows are in)
            lv.Items.Clear();
            lv.ResetRowStates();
            var rows = new List<ListViewItem>();
            foreach (var f in Shown())
            {
                string[] cells;
                if (f.IsHeader)
                    cells = new[]
                    {
                        L.T("Одинаковых файлов: ", "Identical files: ") + f.Copies, L.Size(f.Size), "",
                        L.T("лишние копии: ", "extra copies: ") + L.Size(f.Size * (f.Copies - 1))
                    };
                else if (m == Folders)
                    cells = new[] { f.Name, L.Size(f.Size), f.Folder != null ? f.Folder.Files.ToString("N0", L.Culture) : "", Percent(f.Share) };
                else cells = new[] { f.Name, L.Size(f.Size), f.Modified.ToString("g", L.Culture), f.Dir };
                rows.Add(new ListViewItem(cells) { Tag = f });
            }
            lv.Items.AddRange(rows.ToArray());
            if (m != Dup) { lv.ListViewItemSorter = sorter; lv.Sort(); }
            lv.EndUpdate();
            lv.Loading = scanning;
            lv.Refit();
            lv.EmptyGlyph = res.Scanned ? "@done" : m == Dup ? "@copy" : m == Folders ? "@folder" : "@search";
            if (scanning) lv.EmptyText = "";
            else if (res.Scanned) lv.EmptyText = m == Dup ? L.T("Дубликатов не найдено", "No duplicates found") : m == Folders ? L.T("Папка пуста", "The folder is empty") : L.T("Таких больших файлов нет", "No files that large");
            else lv.EmptyText = m == Folders ? L.T("Выберите папку и нажмите «Найти» — покажем, что в ней занимает место", "Choose a folder and press \"Find\" to see what takes its space")
                                             : L.T("Выберите папку и нажмите «Найти»", "Choose a folder and press \"Find\"");
        }

        static string Percent(double share)
        {
            double p = share * 100;
            return p >= 10 ? p.ToString("0", L.Culture) + " %" : p >= 0.1 ? p.ToString("0.#", L.Culture) + " %" : L.T("< 0,1 %", "< 0.1 %");
        }

        void UpdateSummary()
        {
            int m = mode.SelectedIndex;
            var res = results[m];
            string text = "";
            if (scanning || !res.Scanned) { }
            else if (m == Folders && node != null)
            {
                text = Short(node.Path, 60) + " · " + L.Size(node.Size);
                if (denied > 0) text += L.T(" · нет доступа к папкам: ", " · folders without access: ") + denied.ToString("N0", L.Culture);
            }
            else if (m == Dup)
            {
                var heads = res.Items.Where(i => i.IsHeader).ToList();
                if (heads.Count > 0) text = L.T("Групп: ", "Groups: ") + heads.Count + L.T(" · лишние копии: ", " · extra copies: ") + L.Size(heads.Sum(h => h.Size * (h.Copies - 1)));
            }
            else
            {
                var all = Shown().ToList();
                if (all.Count > 0) text = L.T("Файлов: ", "Files: ") + all.Count + " · " + L.Size(all.Sum(i => i.Size));
            }
            summary.SetText(text);
        }

        // ---------- actions ----------

        /// <summary>The marked row: a file or a folder.</summary>
        FileItem Selected()
        {
            var row = lv.SelectedItems.Count > 0 ? (lv.FocusedItem != null && lv.FocusedItem.Selected ? lv.FocusedItem : lv.SelectedItems[0]) : null;
            var f = row != null ? row.Tag as FileItem : null;
            return f != null && !f.IsHeader ? f : null;
        }

        void ShowMenu(Point at)
        {
            var f = Selected();
            miOpen.Visible = f != null && f.Folder != null;
            miExclude.Enabled = !scanning && !deleting && f != null && !FileOps.IsExcluded(FolderOf(f));
            ThemedRenderer.Dress(menu);
            menu.Show(lv, at);
        }

        static string FolderOf(FileItem f) { return f.Folder != null ? f.Path : f.Dir; }

        void ShowInExplorer()
        {
            var f = Selected();
            if (f == null) return;
            try { System.Diagnostics.Process.Start(Secure.Tool("explorer.exe"), "/select,\"" + f.Path + "\""); }
            catch (Exception ex) { Host.ShowToast(ex.Message, ToastKind.Error); }
        }

        void CopyPath()
        {
            var f = Selected();
            if (f == null) return;
            try { Clipboard.SetText(f.Path); }
            catch (ExternalException) { }   // (another program holds the clipboard)
        }

        void Exclude()
        {
            var f = Selected();
            if (f == null) return;
            string dir = FolderOf(f);
            if (!ThemedDialog.Confirm(Host.Window, L.T("Не трогать папку", "Leave the folder alone"),
                    dir + L.T("\n\nОчистка, автоочистка и поиск файлов будут пропускать её со всем, что внутри. Вернуть можно в меню: «Исключения».",
                              "\n\nCleaning, auto-clean and the file search will skip it with everything inside. Undo it in the menu: Exclusions."),
                    L.T("Не трогать", "Leave alone"), "@shield", false)) return;
            if (!ExcludedForm.Exclude(dir)) return;
            foreach (int m in new[] { Large, Dup }) results[m].Items.RemoveAll(i => !i.IsHeader && FileOps.IsUnder(i.Path, dir));
            Regroup();
            Host.ExclusionsChanged();
            if (mode.SelectedIndex == Folders && node != null) OpenNode(node, 1);
            else { Transition.CrossFade(listHost, Render, 200); UpdateButtons(); }
            Host.ShowToast(L.T("Папка добавлена в исключения", "The folder is excluded"), ToastKind.Success);
        }

        /// <summary>A duplicate group with a single file left is no longer a group.</summary>
        void Regroup()
        {
            var items = results[Dup].Items;
            var count = items.Where(i => !i.IsHeader).GroupBy(i => i.Group).ToDictionary(g => g.Key, g => g.Count());
            items.RemoveAll(i => { int n; return !count.TryGetValue(i.Group, out n) || n < 2; });
            foreach (var h in items) if (h.IsHeader) h.Copies = count[h.Group];
        }

        void MarkCopies()
        {
            // In each group keep the newest file (groups list it first) and tick the rest.
            var keep = new HashSet<FileItem>(results[Dup].Items.Where(i => !i.IsHeader).GroupBy(i => i.Group).Select(g => g.First()));
            foreach (ListViewItem row in lv.Items)
            {
                var f = (FileItem)row.Tag;
                if (!f.IsHeader) lv.SetChecked(row, !keep.Contains(f));
            }
            UpdateButtons();
        }

        List<FileItem> CheckedFiles() { return Shown().Where(i => i.Checkable && i.Checked).ToList(); }

        void UpdateButtons()
        {
            int m = mode.SelectedIndex;
            var sel = CheckedFiles();
            string text = L.T("Удалить в Корзину", "Move to Recycle Bin") + (sel.Count > 0 ? " (" + sel.Count + ")" : "");
            if (btnDelete.Text != text) SetButton(btnDelete, text);
            btnDelete.Enabled = sel.Count > 0 && !scanning && !deleting;
            Show(btnUp, m == Folders);
            btnUp.Enabled = node != null && node.Parent != null && !scanning && !deleting;
            Show(btnInto, m == Folders);
            Show(btnMarkCopies, m == Dup);
            btnMarkCopies.Enabled = results[Dup].Items.Count > 0 && !scanning && !deleting;
            Show(btnClear, sel.Count > 0);
            btnClear.Enabled = !deleting;
            SelectionChanged();
            btnScan.Enabled = btnFolder.Enabled = mode.Enabled = threshold.Enabled = !scanning && !deleting;
            LayoutToolbar(true);
            UpdateSummary();
            LayoutActions(true);
            Host.UpdateStatus();
        }

        readonly HashSet<FlatButton> hidden = new HashSet<FlatButton>();

        void Show(FlatButton b, bool on)
        {
            bool was = !hidden.Contains(b);
            if (on) hidden.Remove(b); else hidden.Add(b);
            if (!Visible) b.Visible = on;
            else if (on && !was) b.Appear();
            else if (!on && was) b.Vanish();
        }

        public override string Status
        {
            get
            {
                string s = L.T("Папка: ", "Folder: ") + folder;
                var sel = CheckedFiles();
                if (sel.Count > 0) s += L.T("  ·  отмечено: ", "  ·  ticked: ") + sel.Count + " (" + L.Size(sel.Sum(f => f.Size)) + ")";
                return s;
            }
        }

        void DoDelete()
        {
            var sel = CheckedFiles();
            if (sel.Count == 0 || deleting || scanning || !Host.CanStartOperation()) return;
            string msg = sel.Count == 1
                ? L.T("Переместить ", "Move ") + L.Quote(sel[0].Name) + L.T(" в Корзину?", " to the Recycle Bin?")
                : string.Format(L.T("Переместить отмеченные файлы ({0}, {1}) в Корзину?", "Move the ticked files ({0}, {1}) to the Recycle Bin?"), sel.Count, L.Size(sel.Sum(f => f.Size)));
            if (mode.SelectedIndex == Dup)
            {
                var count = results[Dup].Items.Where(i => !i.IsHeader).GroupBy(i => i.Group).ToDictionary(g => g.Key, g => g.Count());
                int whole = sel.GroupBy(f => f.Group).Count(g => g.Count() == count[g.Key]);
                if (whole > 0)
                    msg += string.Format(L.T("\n\nВнимание: групп, где отмечены все копии, — {0}. От этих файлов не останется ни одной.",
                        "\n\nWarning: groups with every copy ticked — {0}. No copy of those files will remain."), whole);
            }
            msg += L.T("\n\nИх можно будет восстановить из Корзины.", "\n\nThey can be restored from the Recycle Bin.");
            if (!ThemedDialog.Confirm(Host.Window, L.T("Удаление файлов", "Delete files"), msg, L.T("В Корзину", "To Recycle Bin"), "@trash", true)) return;

            deleting = true;
            var task = Host.BeginTask(L.T("Перемещаем в Корзину…", "Moving to the Recycle Bin…"), 1, 3000 + sel.Count * 50);
            UpdateButtons();
            var th = new Thread(() =>
            {
                var gone = new List<FileItem>();
                string error = null;
                try
                {
                    // What cannot go to the Recycle Bin (too big for it, a network or USB drive) is not destroyed
                    // silently: Windows asks first.
                    Native.MoveToRecycleBin(sel.Select(f => f.Path), true);
                }
                catch (Exception ex) { error = ex.Message; }
                try
                {
                    // Gone only when Windows says "not found" ("access denied" is not gone).
                    gone = sel.Where(f => Secure.Gone(f.Path)).ToList();
                    if (gone.Count > 0) History.Add(HistoryKind.Files, gone.Sum(f => f.Size), string.Join(", ", gone.Select(f => f.Name).Take(20)));
                }
                catch (Exception ex) { error = ex.Message; }
                RunUI(() => DeleteDone(sel, gone, task, error));
            }) { IsBackground = true, Name = "recycle" };
            th.SetApartmentState(ApartmentState.STA);
            th.Start();
        }

        void DeleteDone(List<FileItem> sel, List<FileItem> gone, Activity task, string error)
        {
            deleting = false;
            Host.EndTask(task, gone.Count == sel.Count);
            // The same file may stand in the other lists, too.
            var paths = new HashSet<string>(gone.Select(f => f.Path), StringComparer.OrdinalIgnoreCase);
            foreach (var r in results) r.Items.RemoveAll(i => !i.IsHeader && i.Folder == null && paths.Contains(i.Path));
            Regroup();
            foreach (var f in gone) Forget(f);
            var left = new HashSet<FileItem>(Shown());
            var rows = lv.Items.Cast<ListViewItem>().Where(r => !left.Contains((FileItem)r.Tag)).ToList();
            lv.FadeOutAndRemove(rows, () =>
            {
                if (mode.SelectedIndex != Large) Render();   // (counts of the groups, shares of the folder)
                UpdateButtons();
            });
            UpdateButtons();
            int failed = sel.Count - gone.Count;
            string text = gone.Count > 0 ? L.T("В Корзину перемещено: ", "Moved to the Recycle Bin: ") + gone.Count + " · " + L.Size(gone.Sum(f => f.Size)) : L.T("Файлы не удалены", "The files were not deleted");
            if (gone.Count > 0 && failed > 0) text += L.T(" · не удалось: ", " · failed: ") + failed;
            if (error != null) text += " · " + error;
            Host.ShowToast(text, gone.Count == 0 ? ToastKind.Error : ToastKind.Success);
        }

        /// <summary>Takes a deleted file out of the counted folders above it.</summary>
        void Forget(FileItem f)
        {
            var top = node;
            if (top == null) return;
            while (top.Parent != null) top = top.Parent;
            if (!FileOps.IsUnder(f.Path, top.Path)) return;
            var at = top;
            string rest = f.Path.Substring(top.Path.TrimEnd('\\').Length).TrimStart('\\');
            var parts = rest.Split('\\');
            at.Size -= f.Size; at.Files--;
            for (int i = 0; i < parts.Length - 1; i++)
            {
                at = at.Children.Find(c => c.Name.Equals(parts[i], StringComparison.OrdinalIgnoreCase));
                if (at == null) return;
                at.Size -= f.Size; at.Files--;
            }
        }
    }
}
