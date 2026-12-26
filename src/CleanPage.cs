using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace Wisp
{
    /// <summary>Main tab: the big ring (one-button clean), how full the system drive is, and the list of what to clean.</summary>
    class CleanPage : Page
    {
        readonly CleanRing ring = new CleanRing();
        readonly FlatButton btnClean, btnRescan, btnAuto;
        readonly StatusText hint = new StatusText { Flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis };
        readonly DriveLine drive = new DriveLine();
        readonly Card catCard = new Card();
        readonly CategoryList list = new CategoryList();
        readonly SoftTip tip = new SoftTip();

        List<CleanGroup> groups = new List<CleanGroup>();
        // The groups shown (or about to be shown: the list may still be fading over to them).
        List<CatGroup> cats = new List<CatGroup>();
        bool scanning, cleaning, done, scanAgain;
        /// <summary>A newer scan (or a stop) makes the results of an older one stale; read by the scanning threads.</summary>
        volatile int scanRun;
        volatile bool stopClean;
        Activity scanTask;
        CleanResult lastResult;

        public CleanPage(IHost host) : base(host)
        {
            ring.Click += (s, e) => { if (ring.Clickable) DoClean(); };
            btnClean = Button("@broom", ButtonKind.Primary);
            btnClean.Big = true;
            btnClean.SetBaseHeight(50);
            btnClean.Click += (s, e) => { if (done) StartScan(); else DoClean(); };
            Controls.Add(ring);
            Controls.Add(btnClean);
            Controls.Add(hint);
            Controls.Add(drive);
            drive.Click += (s, e) => PickDrive();

            btnRescan = Button("@refresh", ButtonKind.Ghost);
            btnRescan.SetBaseHeight(32);
            btnRescan.Click += (s, e) => StartScan();
            btnAuto = Button("@timer", ButtonKind.Ghost);
            btnAuto.SetBaseHeight(32);
            btnAuto.Click += (s, e) => Host.OpenMenu();
            catCard.TitleBase = 52;
            list.Loading = true;   // placeholders until the first scan has the categories
            list.CheckedChanged += (s, e) => OnChecksChanged();
            catCard.Controls.Add(list);
            catCard.Controls.Add(btnRescan);
            catCard.Controls.Add(btnAuto);
            catCard.Resize += (s, e) => LayoutCatCard();
            Controls.Add(catCard);
            Resize += (s, e) => LayoutPage();
        }

        // ---------- layout ----------

        void LayoutPage()
        {
            int pad = S(16);
            int leftW = Math.Max(S(320), Math.Min(S(640), (int)(Width * 0.38)));
            btnClean.SetBaseHeight(Height > S(560) ? 50 : 46);
            int below = S(14) + btnClean.Height + S(8) + S(38) + S(6) + S(40);
            // The largest thing on the page, but not out of scale with the rest of it.
            int ringSize = Math.Max(S(160), Math.Min(Math.Min(S(380), (int)(leftW * 0.74f)), Height - pad * 2 - below));
            int top = Math.Max(S(8), (Height - ringSize - below) / 2);
            ring.SetBounds(pad + (leftW - ringSize) / 2, top, ringSize, ringSize);
            btnClean.Top = ring.Bottom + S(14);
            PlaceCleanButton(false);
            hint.SetBounds(pad, btnClean.Bottom + S(8), leftW, S(38));   // two lines
            int lineW = Math.Min(leftW, Math.Max(S(336), ringSize));
            drive.SetBounds(pad + (leftW - lineW) / 2, hint.Bottom + S(6), lineW, S(40));

            int x = pad + leftW + S(20);
            catCard.SetBounds(x, S(8), Math.Max(S(300), Width - x - pad), Math.Max(S(120), Height - S(8) - S(12)));
        }

        readonly object cleanKey = new object();

        /// <summary>Centres the clean button under the ring; a new caption changes its width smoothly.</summary>
        void PlaceCleanButton(bool animate)
        {
            int w = Math.Max(Math.Max(S(220), (int)(ring.Width * 0.8f)), btnClean.PreferredWidth + S(24)), x = ring.Left + (ring.Width - w) / 2;
            if (!animate || !Visible || (w == btnClean.Width && x == btnClean.Left))
            {
                Anim.Cancel(cleanKey);
                btnClean.SetBounds(x, btnClean.Top, w, btnClean.Height);
                return;
            }
            int w0 = btnClean.Width, x0 = btnClean.Left;
            Anim.Run(cleanKey, 200, t => btnClean.SetBounds((int)Math.Round(Anim.Lerp(x0, x, t)), btnClean.Top, (int)Math.Round(Anim.Lerp(w0, w, t)), btnClean.Height));
        }

        void LayoutCatCard(bool smooth = false)
        {
            string auto = AutoText(), again = L.T("Повторить анализ", "Scan again");
            // A narrow card: the words go, the signs stay (each has its note).
            int title = TextDraw.MeasureText(catCard.Title, Theme.HeadFont, Size.Empty, TextFormatFlags.NoPadding).Width + S(18) + S(16);
            if (title + btnAuto.WidthFor(auto) + btnRescan.WidthFor(again) + S(20) > catCard.Width) again = "";
            if (title + btnAuto.WidthFor(auto) + btnRescan.WidthFor(again) + S(20) > catCard.Width) auto = "";
            btnAuto.Text = auto;
            btnRescan.Text = again;
            int aw = btnAuto.WidthFor(auto), rw = btnRescan.WidthFor(again), at = catCard.Width - rw - S(12), y = (catCard.TitleHeight - btnRescan.Height) / 2;
            Glide.To(btnRescan, new Rectangle(at, y, rw, btnRescan.Height), smooth);
            Glide.To(btnAuto, new Rectangle(at - aw - S(4), y, aw, btnAuto.Height), smooth);
            list.SetBounds(S(2), catCard.TitleHeight, catCard.Width - S(4), catCard.Height - catCard.TitleHeight - S(6));
        }

        public override void ApplyScale()
        {
            LayoutCatCard();
            LayoutPage();
            ring.Invalidate();
        }

        // ---------- language / theme ----------

        public override void ApplyLanguage()
        {
            catCard.Title = L.T("Что очищать", "What to clean");
            drive.Read(Drives.Chosen);
            tip.SetToolTip(drive, L.T("Какой диск очищать. Сетевые диски и папки на серверах программа не трогает никогда",
                "Which drive to clean. Network drives and folders on servers are never touched"), L.T("Диск для очистки", "Drive to clean"));
            tip.SetToolTip(btnRescan, L.T("Найти мусор заново (F5)", "Look for junk again (F5)"), L.T("Повторить анализ", "Scan again"));
            foreach (var c in AllItems()) SetBadge(c);
            UpdateTexts();
            ring.Retell();
            AutoCleanChanged();
            LayoutPage();
            list.Invalidate();
            catCard.Invalidate();
            drive.Invalidate();
        }

        public override void ApplyTheme()
        {
            base.ApplyTheme();
            list.Invalidate();
            ring.Invalidate();
        }

        static string AutoText()
        {
            if (!Settings.AutoClean) return L.T("Автоочистка: выключена", "Auto-clean: off");
            switch (Settings.Schedule)
            {
                case Schedule.Daily: return L.T("Автоочистка: каждый день", "Auto-clean: daily");
                case Schedule.Weekly: return L.T("Автоочистка: раз в неделю", "Auto-clean: weekly");
                default: return L.T("Автоочистка: меньше ", "Auto-clean: below ") + Settings.ThresholdGb + L.T(" ГБ", " GB");
            }
        }

        /// <summary>The auto-clean settings changed (they are in the menu): the button and its note say how it is now.</summary>
        public void AutoCleanChanged()
        {
            string text;
            if (!Settings.AutoClean)
                text = L.T("Включите в меню — и отмеченное здесь будет очищаться само, из трея", "Turn it on in the menu and what is ticked here is cleaned by itself, from the tray");
            else
            {
                text = L.T("Само очищается то, что отмечено в этом списке", "What is ticked in this list is cleaned by itself") +
                    (Settings.CleanDrive.Length > 0 ? L.T(", на диске ", ", on drive ") + Settings.CleanDrive + ":" : "") + L.T(". Настройки — в меню.", ". Its settings are in the menu.");
                var last = History.Load(200).FirstOrDefault(e => e.Kind == HistoryKind.Auto);
                if (last != null) text += L.T("\nПоследняя: ", "\nLast: ") + L.When(last.When) + " · " + L.Size(last.Bytes);
            }
            tip.SetToolTip(btnAuto, text, AutoText());
            LayoutCatCard(true);
        }

        void UpdateTexts()
        {
            long sel = SelectedBytes();
            if (cleaning) btnClean.Text = L.T("Очистка…", "Cleaning…");
            else if (done)
            {
                ring.Caption = lastResult != null && lastResult.Freed > 0 ? L.T("освобождено", "freed") : L.T("ничего не удалено", "nothing removed");
                btnClean.Text = L.T("Проверить снова", "Check again");
                btnClean.Glyph = "@refresh";
            }
            else
            {
                ring.Caption = scanning ? L.T("анализ…", "scanning…") : sel > 0 ? L.T("можно освободить", "can be freed")
                    : cats.Sum(g => g.TotalSize) > 0 ? L.T("ничего не отмечено", "nothing is ticked") : L.T("мусора не найдено", "no junk found");
                btnClean.Text = L.T("Очистить", "Clean");
                btnClean.Glyph = "@broom";
            }
            PlaceCleanButton(true);
            btnClean.Enabled = !cleaning && !scanning && (done || sel > 0);
            btnRescan.Enabled = !cleaning && !scanning;
            ring.Clickable = !cleaning && !scanning && !done && sel > 0;
            list.Locked = cleaning;
            drive.Enabled = !cleaning;
            ring.Invalidate();
            UpdateHint();
        }

        void UpdateHint()
        {
            if (scanning) hint.SetText(L.T("Ищем ненужные файлы…", "Looking for junk files…"));
            else if (cleaning) hint.SetText(L.T("Удаляем отмеченное…", "Removing what is ticked…"));
            else if (done && lastResult != null)
            {
                string t = L.T("Удалено файлов: ", "Files removed: ") + lastResult.Files.ToString("N0", L.Culture);
                if (lastResult.Failed > 0) t += L.T(" · заняты и пропущены: ", " · in use, skipped: ") + lastResult.Failed.ToString("N0", L.Culture);
                if (lastResult.Busy.Count > 0) t += "\n" + L.T("Программы запущены, пропущено: ", "Programs are running, skipped: ") + string.Join(", ", lastResult.Busy);
                hint.SetText(t);
            }
            else
            {
                int n = AllItems().Count(i => i.Checked && i.Tickable && i.Size > 0);
                hint.SetText(n > 0 ? L.T("Отмечено пунктов: ", "Items ticked: ") + n : L.T("Отметьте справа, что очищать", "Tick what to clean on the right"));
            }
        }

        // ---------- data ----------

        IEnumerable<CatItem> AllItems() { return cats.SelectMany(g => g.Items); }

        long SelectedBytes() { return cats.Sum(g => g.CheckedSize); }

        public bool Busy { get { return scanning || cleaning; } }
        public override bool Working { get { return cleaning || storeCleaning; } }

        protected override void FirstActivate() { StartScan(); }

        protected override void OnActivated() { drive.Read(Drives.Chosen); }

        public override void RefreshData()
        {
            drive.Read(Drives.Chosen);
            if (!Busy) StartScan();
        }

        // ---------- the drive ----------

        readonly ContextMenuStrip driveMenu = new ContextMenuStrip();

        void PickDrive()
        {
            if (cleaning || !drive.Many) return;
            driveMenu.Items.Clear();
            var all = Drives.All();
            string now = Drives.Chosen;
            Action<string, string> add = (root, text) =>
            {
                var mi = new ToolStripMenuItem(text) { Tag = root == now ? "@check" : root.Length == 0 ? "@layers" : "@disk" };
                mi.Click += (s, e) => ChooseDrive(root);
                driveMenu.Items.Add(mi);
            };
            add("", L.T("Все диски", "All drives") + "  ·  " + L.T("свободно ", "") + L.Size(all.Sum(d => d.Free)) + L.T("", " free"));
            driveMenu.Items.Add(new ToolStripSeparator());
            foreach (var d in all)
                add(d.Root, d.Letter + (d.Label.Length > 0 ? " " + (d.Label.Length > 24 ? d.Label.Substring(0, 23) + "…" : d.Label) : "") +
                    (d.Root.Equals(CleanCatalog.SystemDrive, StringComparison.OrdinalIgnoreCase) ? L.T(" (Windows)", " (Windows)") : "") + "  ·  " +
                    string.Format(L.T("свободно {0} из {1}", "{0} free of {1}"), L.Size(d.Free), L.Size(d.Total)));
            ThemedRenderer.Dress(driveMenu);
            // In the middle under the line, or over it when there is no room.
            driveMenu.Show(drive, new Point((drive.Width - driveMenu.Width) / 2, drive.LineHeight + S(2)));
        }

        /// <summary>root: "D:\\", or "" for all of them. What is found there is counted at once.</summary>
        void ChooseDrive(string root)
        {
            if (cleaning) return;
            string letter = root.Length > 0 ? root.Substring(0, 1) : "";
            if (letter == Settings.CleanDrive) return;
            Settings.CleanDrive = letter;
            Settings.Save();
            drive.Read(Drives.Chosen);
            AutoCleanChanged();
            if (scanning) StopScan(scanRun);
            StartScan();
        }

        /// <summary>The list of folders to leave alone changed: what was found is counted again.</summary>
        public void ExclusionsChanged()
        {
            if (scanning) StopScan(scanRun);
            if (cleaning) scanAgain = true;
            else if (groups.Count > 0) StartScan();
        }

        public void StartScan()
        {
            if (Busy) return;
            scanning = true;
            done = false;
            lastResult = null;
            int run = ++scanRun;
            ring.SetBytes(0, false);
            ring.SetState(RingState.Scanning);
            if (cats.Count == 0) list.Loading = true;
            UpdateTexts();
            scanTask = Host.BeginTask(L.T("Поиск ненужных файлов…", "Looking for junk files…"), 1, 8000, () => StopScan(run));

            var th = new Thread(() =>
            {
                try { ScanNow(run); }
                catch (Exception ex)
                {
                    // Never a dead page: the scan ends, with what is known so far.
                    RunUI(() =>
                    {
                        if (run != scanRun) return;
                        ScanDone(run, false);
                        Host.ShowToast(L.T("Анализ прерван: ", "The scan stopped: ") + ex.Message, ToastKind.Error);
                    });
                }
            }) { IsBackground = true, Name = "scan" };
            th.SetApartmentState(ApartmentState.STA);
            th.Start();
        }

        void ScanNow(int run)
        {
            var built = CleanCatalog.Build();
            var made = built.Select(MakeCat).ToList();
            RunUI(() =>
            {
                if (run != scanRun) return;
                groups = built;
                cats = made;
                // Groups opened before stay open.
                var open = new HashSet<string>(list.Groups.Where(g => g.Expanded).Select(g => ((CleanGroup)g.Tag).Id));
                foreach (var c in made) c.Expanded = open.Contains(((CleanGroup)c.Tag).Id);
                Transition.CrossFade(list, () => list.SetGroups(made), 220);
            });
            if (run != scanRun) return;
            var map = made.SelectMany(c => c.Items).ToDictionary(i => (CleanItem)i.Tag);
            int seen = 0;
            Cleaner.Scan(built, item => RunUI(() =>
            {
                CatItem ci;
                if (run != scanRun || !map.TryGetValue(item, out ci)) return;
                Take(ci);
                if (scanTask != null) scanTask.Progress(++seen / (float)Math.Max(1, map.Count));
                ring.SetBytes(SelectedBytes());
            }), () => run != scanRun);
            RunUI(() => ScanDone(run, true));
        }

        CatGroup MakeCat(CleanGroup g)
        {
            var cg = new CatGroup { Tag = g, Glyph = g.Glyph, Name = () => g.Name, Desc = () => g.Desc };
            foreach (var it in g.Items)
            {
                var item = it;
                var ci = new CatItem
                {
                    Tag = item, Name = () => item.Name, Note = () => item.Note, Checked = item.Checked, Warn = item.Risky,
                    DisabledText = () => L.T("сейчас запущен — закройте, чтобы очистить", "is running — close it to clean"),
                };
                if (item.Special == Special.WindowsOld) ci.Open = OpenStorageSettings;
                if (item.Special == Special.ComponentStore) ci.Open = ci.Act = CheckStore;
                SetBadge(ci);
                cg.Items.Add(ci);
            }
            return cg;
        }

        static void SetBadge(CatItem ci)
        {
            if (((CleanItem)ci.Tag).Special == Special.ComponentStore) ci.Badge = L.T("Проверить", "Check");
        }

        /// <summary>Shows what the scan of an item found.</summary>
        void Take(CatItem ci)
        {
            var item = (CleanItem)ci.Tag;
            ci.Disabled = item.BusyNow;
            if (ci.Size == item.Size) { list.Invalidate(); return; }
            ci.Size = item.Size;
            list.SizeArrived(ci);
        }

        bool StopScan(int run)
        {
            if (run != scanRun || !scanning) return false;
            scanRun++;
            if (scanTask != null) scanTask.Stopped();
            // What was not reached is not offered: its size is not known.
            foreach (var ci in AllItems()) if (ci.Size < 0) ci.Size = 0;
            ScanDone(scanRun, true);
            return true;
        }

        void ScanDone(int run, bool ok)
        {
            if (run != scanRun) return;
            scanning = false;
            list.Loading = false;
            list.Invalidate();
            Host.EndTask(scanTask, ok);
            scanTask = null;
            ring.SetBytes(SelectedBytes());
            ring.SetState(RingState.Ready);
            drive.Read(Drives.Chosen);
            UpdateTexts();
            Host.UpdateStatus();
        }

        void OnChecksChanged()
        {
            foreach (var ci in AllItems()) if (ci.Tickable) ((CleanItem)ci.Tag).Checked = ci.Checked;
            Settings.Save();
            if (!Busy)
            {
                if (done)
                {
                    // Choosing something new after a clean goes back to the "ready" view.
                    done = false;
                    ring.SetState(RingState.Ready);
                }
                ring.SetBytes(SelectedBytes());
            }
            UpdateTexts();
            Host.UpdateStatus();
        }

        void DoClean()
        {
            if (Busy || !Host.CanStartOperation()) return;
            var items = AllItems().Where(i => i.Checked && i.Tickable && i.Size > 0).Select(i => (CleanItem)i.Tag).ToList();
            if (items.Count == 0)
            {
                Host.ShowToast(L.T("Нечего очищать: отметьте пункты в списке", "Nothing to clean: tick items in the list"), ToastKind.Info);
                return;
            }
            cleaning = true;
            stopClean = false;
            ring.SetBytes(0, false);
            ring.SetState(RingState.Cleaning);
            UpdateTexts();
            var task = Host.BeginTask(L.T("Очистка…", "Cleaning…"), 1, 15000, () => stopClean = true);
            var th = new Thread(() =>
            {
                var result = new CleanResult();
                string error = null;
                try
                {
                    result = Cleaner.Clean(items, (freed, total) =>
                    {
                        float part = total > 0 ? (float)Math.Min(1.0, freed / (double)total) : 1f;
                        task.Progress(part);
                        Post(() =>
                        {
                            if (!cleaning) return;
                            ring.SetProgress(part);
                            ring.SetBytes(freed);
                            ring.Caption = L.T("очистка… ", "cleaning… ") + (int)(100 * part) + "%";
                        });
                    }, () => stopClean);
                }
                catch (Exception ex) { error = ex.Message; }
                try
                {
                    if (result.Freed > 0) History.Add(HistoryKind.Manual, result.Freed, string.Join(", ", result.Items));
                    // Measured again quietly, so the list shows what is left (files in use, say).
                    foreach (var i in items) Cleaner.ScanItem(i, null);
                }
                catch { }
                RunUI(() => CleanDone(result, task, error));
            }) { IsBackground = true, Name = "clean" };
            th.SetApartmentState(ApartmentState.STA);
            th.Start();
        }

        void CleanDone(CleanResult result, Activity task, string error)
        {
            cleaning = false;
            done = true;
            lastResult = result;
            if (result.Stopped) task.Stopped();
            Host.EndTask(task, error == null);
            ring.SetProgress(1);
            Anim.Delay(220, () =>
            {
                if (!done) return;   // (a new scan was started meanwhile)
                ring.SetState(RingState.Done);
                ring.SetBytes(result.Freed);
                UpdateTexts();
            });
            foreach (var ci in AllItems()) Take(ci);
            drive.Read(Drives.Chosen);
            UpdateTexts();
            Host.UpdateStatus();
            string text = result.Stopped ? L.T("Очистка остановлена. Освобождено ", "Cleaning stopped. Freed ") + L.Size(result.Freed)
                : result.Freed > 0 ? L.T("Освобождено ", "Freed ") + L.Size(result.Freed)
                : L.T("Ничего не удалено: файлы заняты другими программами", "Nothing removed: the files are in use by other programs");
            if (error != null) text = L.T("Очистка прервана: ", "Cleaning broke off: ") + error;
            else if (result.Freed > 0 && result.Failed > 0) text += L.T(" · часть файлов занята и пропущена", " · some files were in use and skipped");
            Host.ShowToast(text, error != null ? ToastKind.Error : result.Freed > 0 && !result.Stopped ? ToastKind.Success : ToastKind.Info);
            if (scanAgain) { scanAgain = false; Anim.Delay(1500, () => { if (!Busy) StartScan(); }); }
        }

        /// <summary>Called by the main window after a background auto-clean.</summary>
        public void AfterAutoClean()
        {
            AutoCleanChanged();
            if (!Busy && groups.Count > 0) StartScan();
        }

        public override string Status
        {
            get
            {
                if (scanning) return L.T("Анализ…", "Scanning…");
                if (cleaning) return L.T("Очистка…", "Cleaning…");
                return string.Format(L.T("Найдено: {0}  ·  отмечено: {1}  ·  всего освобождено с Wisp Cleaner: {2}",
                    "Found: {0}  ·  ticked: {1}  ·  freed with Wisp Cleaner so far: {2}"),
                    L.Size(cats.Sum(g => g.TotalSize)), L.Size(SelectedBytes()), L.Size(History.TotalFreed()));
            }
        }

        // ---------- what Windows removes itself ----------

        /// <summary>Windows.old is removed by Windows only: by hand it leaves protected files behind and the way back is lost without a word.</summary>
        void OpenStorageSettings()
        {
            try
            {
                Secure.StartAsUser("explorer.exe", "ms-settings:storagesense", false);
                Host.ShowToast(L.T("Откройте «Временные файлы» и отметьте предыдущие установки Windows", "Open \"Temporary files\" and tick the previous Windows installations"), ToastKind.Info);
            }
            catch (Exception ex) { Host.ShowToast(L.T("Параметры не открылись: ", "Settings did not open: ") + ex.Message, ToastKind.Error); }
        }

        bool storeChecking, storeCleaning;

        /// <summary>Asks Windows how much its component store holds that newer updates replaced, and offers to clean it.</summary>
        void CheckStore()
        {
            if (storeChecking || storeCleaning)
            {
                Host.ShowToast(L.T("Хранилище уже проверяется — ход внизу окна", "The store is being checked already — see the bottom of the window"), ToastKind.Info);
                return;
            }
            if (!Secure.IsElevated)
            {
                Host.ShowToast(L.T("Для этого нужны права администратора", "This needs administrator rights"), ToastKind.Info);
                return;
            }
            storeChecking = true;
            bool stop = false;
            var task = Host.BeginTask(L.T("Windows измеряет хранилище компонентов, 10–15 минут…", "Windows is measuring the component store, 10–15 minutes…"), 1, 600000, () => stop = true);
            var th = new Thread(() =>
            {
                string error = null;
                ComponentStore.Info info = null;
                try { info = ComponentStore.Analyze(() => stop, p => task.Progress(p), out error); }
                catch (Exception ex) { error = ex.Message; }
                Post(() =>
                {
                    storeChecking = false;
                    if (info == null && error == null) task.Stopped();
                    Host.EndTask(task, info != null || error == null);
                    if (error != null) { Host.ShowToast(L.T("Хранилище не удалось проверить: ", "The store could not be checked: ") + error, ToastKind.Error); return; }
                    if (info != null) { StoreChecked(info); return; }
                    // Only DISM can be stopped: the servicing process finishes the measurement it was given, and the next one waits for it.
                    Host.ShowToast(L.T("Проверка остановлена. Windows ещё досчитает в фоне, новая проверка подождёт её",
                        "The check was stopped. Windows still finishes counting in the background, a new check waits for that"), ToastKind.Info);
                });
            }) { IsBackground = true, Name = "component store" };
            th.Start();
        }

        void StoreChecked(ComponentStore.Info info)
        {
            string sizes = L.T("Хранилище занимает ", "The store takes ") + L.Size(info.Actual) + L.T(", из них старые версии и временные данные — ", ", of which old versions and temporary data ") + L.Size(info.Old) + ".";
            if (!info.Recommended && info.Packages == 0)
            {
                ThemedDialog.Info(Host.Window, L.T("Чистить нечего", "Nothing to clean"),
                    sizes + L.T("\n\nWindows считает, что очистка сейчас не нужна.", "\n\nWindows says a clean-up is not needed now."), false);
                return;
            }
            if (!ThemedDialog.Confirm(Host.Window, L.T("Хранилище компонентов", "Component store"),
                    sizes + L.T("\nПакетов, которые можно убрать: ", "\nPackages that can be removed: ") + info.Packages +
                    L.T(".\n\nWindows уберёт версии файлов, которые заменены новыми обновлениями. Обычно это 5–20 минут, прервать нельзя. Установленные обновления останутся, и их по-прежнему можно будет удалить.",
                        ".\n\nWindows removes versions of files that newer updates replaced. This usually takes 5–20 minutes and cannot be stopped. Installed updates stay and can still be uninstalled."),
                    L.T("Очистить", "Clean"), "@broom", false)) return;
            if (!Host.CanStartOperation()) return;
            storeCleaning = true;
            long before = FreeSpace();
            var task = Host.BeginTask(L.T("Windows очищает хранилище компонентов… Не выключайте компьютер", "Windows is cleaning the component store… Do not turn the PC off"), 1, 600000);
            var th = new Thread(() =>
            {
                string error = null;
                bool ok = false, restart = false;
                try { ok = ComponentStore.Clean(p => task.Progress(p), out error, out restart); }
                catch (Exception ex) { error = ex.Message; }
                Post(() =>
                {
                    storeCleaning = false;
                    Host.EndTask(task, ok);
                    drive.Read(Drives.Chosen);
                    long freed = Math.Max(0, FreeSpace() - before);
                    if (!ok) { Host.ShowToast(L.T("Windows не очистила хранилище: ", "Windows did not clean the store: ") + error, ToastKind.Error); return; }
                    if (freed > 0) History.Add(HistoryKind.Manual, freed, L.T("Хранилище компонентов", "Component store"));
                    Host.UpdateStatus();
                    Host.ShowToast(L.T("Хранилище очищено", "The store is clean") + (freed > 0 ? " · " + L.Size(freed) : "") +
                        (restart ? L.T(" · остальное после перезагрузки", " · the rest after a restart") : ""), ToastKind.Success);
                });
            }) { IsBackground = false, Name = "component store" };
            th.Start();
        }

        static long FreeSpace()
        {
            try { return new System.IO.DriveInfo(CleanCatalog.SystemDrive).TotalFreeSpace; }
            catch (System.IO.IOException) { return 0; }
        }
    }
}
