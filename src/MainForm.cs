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
    class MainForm : Form, IHost
    {
        public static readonly int ShowMessage = RegisterWindowMessage(Program.Instance + ".Show");

        readonly Panel root = new BufferedPanel(), header = new BufferedPanel(), content = new BufferedPanel();
        readonly Panel pageHost = new BufferedPanel(), footer = new BufferedPanel();
        readonly TabBar tabBar = new TabBar();
        readonly FlatButton btnStop, btnNotice;
        readonly MenuButton btnMenu = new MenuButton();
        readonly MenuPanel menu = new MenuPanel();
        readonly SoftTip tip = new SoftTip();
        readonly TaskBar taskBar = new TaskBar();
        /// <summary>Running jobs, oldest first: the footer shows the newest.</summary>
        readonly List<Activity> tasks = new List<Activity>();
        /// <summary>A job of this run (since the bar last started) failed or was stopped: no tick at the end.</summary>
        bool runFailed, runStopped;
        /// <summary>When the bar's run started: a long one that ends in the background flashes the taskbar button.</summary>
        DateTime runSince;
        readonly System.Windows.Forms.Timer footerTimer = new System.Windows.Forms.Timer { Interval = 200 };
        readonly StatusLine status = new StatusLine();
        readonly Toast toast = new Toast();
        readonly CleanPage cleanPage;
        readonly AppsPage appsPage;
        readonly BrowsersPage browsersPage;
        readonly FilesPage filesPage;
        readonly Page[] pages;
        readonly System.Windows.Forms.Timer autoTimer = new System.Windows.Forms.Timer { Interval = 60 * 1000 };
        readonly ContextMenuStrip trayMenu = new ContextMenuStrip();
        readonly ToolStripMenuItem miOpen, miCleanNow, miExit;
        NotifyIcon tray;
        int currentTab;
        int titleWidth;
        bool instantTab, allowShow, exiting, autoRunning, fading;
        public int StartTab;

        const string Name_ = "Wisp Cleaner";

        static int S(int v) { return Theme.S(v); }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int RegisterWindowMessage(string name);

        public MainForm(bool startHidden)
        {
            allowShow = !startHidden;
            Font = Theme.UiFont;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterScreen;
            // Never larger than the screen (1080p at 150 %, a 1366×768 laptop): the footer would be under the taskbar.
            var room = Screen.FromPoint(MousePosition).WorkingArea.Size;
            var frame = SizeFromClientSize(Size.Empty);
            ClientSize = new Size(Math.Min(S(1180), room.Width - frame.Width), Math.Min(S(720), room.Height - frame.Height));
            MinimumSize = new Size(Math.Min(S(900), room.Width), Math.Min(S(580), room.Height));
            KeyPreview = true;
            DoubleBuffered = true;
            // One paint buffer for everything, as large as the screen. The default (225 x 96) made every larger control
            // create and free a picture of its own size on every frame: megabytes sixty times a second.
            FitBuffer();
            Icon = Logo.AppIcon;
            Opacity = 0;

            // ----- header: brand, tabs, menu -----
            header.Dock = DockStyle.Top;
            header.Height = S(56);
            header.Paint += PaintHeader;
            tabBar.Height = header.Height;
            tabBar.AddTab("", "@broom");
            tabBar.AddTab("", "@apps");
            tabBar.AddTab("", "@globe");
            tabBar.AddTab("", "@folder");
            tabBar.SelectedIndexChanged += (s, e) => OnTabChanged();
            // The junk (Windows' and the browsers'), then what is looked through by hand.
            tabBar.Arrange(new[] { 0, 2 }, new[] { 1, 3 });
            btnMenu.Click += (s, e) => ShowMenu();
            menu.Rows = MenuRows;
            menu.Button = btnMenu;
            menu.Room = () => new Rectangle(Side + S(12), header.Bottom + S(2), Math.Max(S(300), header.Width - Side * 2 - S(24)), root.ClientSize.Height - header.Bottom - S(12));
            menu.Closed += () => btnMenu.Open = false;
            header.Controls.Add(tabBar);
            header.Controls.Add(btnMenu);
            header.Resize += (s, e) => LayoutHeader();

            // ----- pages: not docked (docking skips hidden controls); sized by hand -----
            cleanPage = new CleanPage(this);
            appsPage = new AppsPage(this);
            browsersPage = new BrowsersPage(this);
            filesPage = new FilesPage(this);
            pages = new Page[] { cleanPage, appsPage, browsersPage, filesPage };
            foreach (var p in pages)
            {
                p.Visible = p == cleanPage;
                pageHost.Controls.Add(p);
            }
            pageHost.Dock = DockStyle.Fill;
            pageHost.Resize += (s, e) => PlacePages();
            content.Dock = DockStyle.Fill;
            content.Controls.Add(pageHost);

            // ----- footer -----
            footer.Dock = DockStyle.Bottom;
            footer.Height = S(FooterH);
            status.SetBounds(S(18), 0, S(700), footer.Height);
            // Files that go only at a restart.
            btnNotice = new FlatButton("", "@refresh", ButtonKind.Ghost);
            btnNotice.SetBaseHeight(36);
            btnNotice.Tint = () => Theme.Current.Warning;
            btnNotice.Visible = false;
            btnNotice.Click += (s, e) => NoticeClicked();
            footer.Controls.Add(status);
            footer.Controls.Add(btnNotice);
            taskBar.Size = new Size(S(150), S(28));
            taskBar.Source = () => Current;
            footer.Controls.Add(taskBar);
            // Stops the running job (a hung one too); shown only while that job can be stopped.
            taskBar.SeenChanged += LayoutFooter;
            btnStop = new FlatButton("", "@close", ButtonKind.Danger);
            btnStop.VisibleChanged += (s, e) => LayoutFooter();
            btnStop.SetBaseHeight(36);
            btnStop.Font = Theme.UiBold;
            btnStop.Visible = false;
            btnStop.Click += (s, e) =>
            {
                var a = Current;
                if (a != null) a.AskCancel();
                UpdateStatus();
            };
            footer.Controls.Add(btnStop);
            footer.Resize += (s, e) => LayoutFooter();
            // The status line follows the running job's stage a few times a second; StatusText smooths the changes.
            footerTimer.Tick += (s, e) => UpdateStatus();

            // Docking: later-added controls are docked first (outermost).
            root.Dock = DockStyle.Fill;
            root.Controls.Add(content);
            root.Controls.Add(footer);
            root.Controls.Add(header);
            root.Controls.Add(toast);
            root.Controls.Add(menu);
            root.Resize += (s, e) => { toast.Reposition(ToastAnchor()); menu.Close(); };
            Deactivate += (s, e) => menu.Close();
            Controls.Add(root);

            // ----- tray (only while auto-clean is on) -----
            miOpen = TrayItem("@open", (s, e) => ShowFromTray());
            miCleanNow = TrayItem("@broom", (s, e) => RunAutoClean(true));
            trayMenu.Items.Add(new ToolStripSeparator());
            miExit = TrayItem("@power", (s, e) => ExitApp());
            trayMenu.Opening += (s, e) => ThemedRenderer.Dress(trayMenu);
            autoTimer.Tick += (s, e) => { if (AutoCleanDue()) RunAutoClean(false); };
            autoTimer.Start();

            ApplyTheme();
            ApplyLanguage();
            UpdateTray();
        }

        ToolStripMenuItem TrayItem(string glyph, EventHandler click)
        {
            var mi = new ToolStripMenuItem { Tag = glyph };
            mi.Click += click;
            trayMenu.Items.Add(mi);
            return mi;
        }

        public Form Window { get { return this; } }

        static void FitBuffer()
        {
            BufferedGraphicsManager.Current.MaximumBuffer = new Size(SystemInformation.VirtualScreen.Width + 1, SystemInformation.VirtualScreen.Height + 1);
        }

        void PaintHeader(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            int size = S(30);
            Logo.DrawSharp(g, Side + S(18), (header.Height - size) / 2, size);
            const TextFormatFlags flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding;
            TextDraw.DrawText(g, Name_, Theme.TitleFont, new Rectangle(Side + S(58), 0, titleWidth, header.Height), Theme.Current.Text, flags);
        }

        // ---------- language ----------

        static void SetButton(FlatButton b, string text)
        {
            b.Text = text;
            b.Width = b.PreferredWidth;
        }

        void ApplyLanguage()
        {
            Text = L.T("Wisp Cleaner — очистка диска", "Wisp Cleaner — disk cleanup");
            tabBar.SetTabText(0, L.T("Очистка", "Clean"));
            tabBar.SetTabText(1, L.T("Программы", "Programs"));
            tabBar.SetTabText(2, L.T("Браузеры", "Browsers"));
            tabBar.SetTabText(3, L.T("Файлы", "Files"));
            miOpen.Text = L.T("Открыть Wisp Cleaner", "Open Wisp Cleaner");
            miCleanNow.Text = L.T("Очистить сейчас", "Clean now");
            miExit.Text = L.T("Выход", "Exit");
            btnMenu.Text = L.T("Меню", "Menu");
            tip.SetToolTip(btnMenu, L.T("Язык, тема, автоочистка, журнал", "Language, theme, auto-clean, journal"));
            if (menu.IsOpen) menu.Refresh();
            ShowNotice();
            SetButton(btnStop, L.T("Прервать", "Stop"));
            tip.SetToolTip(btnStop, L.T("Остановить то, что выполняется сейчас (например, если зависло)", "Stop what is running now (for example, if it hangs)"));
            foreach (var p in pages) p.ApplyLanguage();
            LayoutHeader();
            LayoutFooter();
            UpdateStatus();
        }

        void OnLanguageClick()
        {
            Transition.CrossFade(root, () =>
            {
                L.En = !L.En;
                L.Save();
                ApplyLanguage();
            }, 340);
        }

        // ---------- theme ----------

        void ApplyTheme()
        {
            var p = Theme.Current;
            BackColor = p.Bg;
            foreach (Control c in new Control[] { root, header, content, pageHost, footer })
                c.BackColor = p.Bg;
            foreach (var page in pages) page.ApplyTheme();
            if (IsHandleCreated) Theme.ApplyTitleBar(Handle);
            root.Invalidate(true);
        }

        void OnThemeClick()
        {
            Transition.CrossFade(root, () =>
            {
                Theme.Current = Theme.Current.IsDark ? Theme.Light : Theme.Dark;
                Theme.Save();
                ApplyTheme();
            }, 340);
        }

        // ---------- the menu ----------

        void SetSize(int size)
        {
            Settings.UiSize = size;
            Settings.Save();
            float z = ZoomFor(ClientSize);
            if (Math.Abs(z - Theme.Zoom) > 0.001f)
            {
                Transition.FinishAll();
                Grow(z);
            }
            if (size > 0 && z < size / 100f - 0.01f)
                ShowToast(L.T("Крупнее в этом окне не помещается — увеличьте окно", "Larger does not fit this window — make it bigger"), ToastKind.Info);
        }

        static readonly int[] Sizes = { 0, 85, 100, 115, 130, 150 };

        static readonly int[] Thresholds = { 5, 10, 20, 50 };

        List<MenuRow> MenuRows()
        {
            var line = new MenuRow { Line = true };
            var rows = new List<MenuRow>
            {
                new MenuRow { Key = "lang", Glyph = "@globe", Text = L.T("Язык", "Language"), Options = new[] { "Русский", "English" }, Picked = () => L.En ? 1 : 0, Pick = i => OnLanguageClick() },
                new MenuRow { Key = "theme", Glyph = Theme.Current.IsDark ? "@moon" : "@sun", Text = L.T("Тема", "Theme"), Options = new[] { L.T("Тёмная", "Dark"), L.T("Светлая", "Light") }, Picked = () => Theme.Current.IsDark ? 0 : 1, Pick = i => OnThemeClick() },
                new MenuRow { Key = "size", Glyph = "@text", Text = L.T("Размер интерфейса, %", "Interface size, %"), Below = true, Options = Sizes.Select(z => z == 0 ? L.T("Авто", "Auto") : z.ToString()).ToArray(),
                    Picked = () => Math.Max(0, Array.IndexOf(Sizes, Settings.UiSize)), Pick = i => SetSize(Sizes[i]) },
                line,
                new MenuRow { Key = "auto", Glyph = "@timer", Text = L.T("Автоочистка в фоне", "Auto-clean in the background"), On = () => Settings.AutoClean, Do = () => SetAutoClean(!Settings.AutoClean) },
            };
            if (Settings.AutoClean)
            {
                rows.Add(new MenuRow { Key = "when", Glyph = "@clock", Text = L.T("Когда очищать отмеченное", "When to clean what is ticked"), Below = true,
                    Options = new[] { L.T("Каждый день", "Daily"), L.T("Раз в неделю", "Weekly"), L.T("Мало места", "Low space") }, Picked = () => (int)Settings.Schedule, Pick = i => SetSchedule((Schedule)i) });
                if (Settings.Schedule == Schedule.LowSpace)
                    rows.Add(new MenuRow { Key = "low", Glyph = "@disk", Text = L.T("Свободно меньше, ГБ", "Free space below, GB"), Options = Thresholds.Select(t => t.ToString()).ToArray(),
                        Picked = () => Math.Max(0, Array.IndexOf(Thresholds, Settings.ThresholdGb)), Pick = i => { Settings.ThresholdGb = Thresholds[i]; Settings.Save(); cleanPage.AutoCleanChanged(); } });
                rows.Add(new MenuRow { Key = "start", Glyph = "@power", Text = L.T("Запускать вместе с Windows", "Start with Windows"), On = () => autostartGoal ?? Settings.Autostart, Do = () => SetAutostart(!(autostartGoal ?? Settings.Autostart)) });
            }
            rows.AddRange(new[]
            {
                line,
                new MenuRow { Key = "skip", Glyph = "@shield", Text = L.T("Исключения…", "Exclusions…"), Do = ShowExclusions },
                new MenuRow { Key = "log", Glyph = "@history", Text = L.T("Журнал очисток", "Cleaning journal"), Do = () => { HistoryForm.ShowFor(this); UpdateStatus(); } },
                new MenuRow { Key = "backup", Glyph = "@folder", Text = L.T("Папка резервных копий", "Backup folder"), Do = OpenBackups },
                line,
                new MenuRow { Key = "news", Glyph = "@info", Text = L.T("Что нового в ", "What's new in ") + Name_ + " " + typeof(MainForm).Assembly.GetName().Version.ToString(3), Do = ShowNews },
            });
            return rows;
        }

        public void OpenMenu()
        {
            if (!menu.IsOpen) ShowMenu();
        }

        void ShowExclusions()
        {
            if (ExcludedForm.ShowFor(this)) ExclusionsChanged();
        }

        public void ExclusionsChanged() { cleanPage.ExclusionsChanged(); }

        /// <summary>Copies of removed registry entries (.reg): a double-click on one brings it back.</summary>
        void OpenBackups()
        {
            try
            {
                Directory.CreateDirectory(Settings.BackupDir);
                System.Diagnostics.Process.Start(Secure.Tool("explorer.exe"), "\"" + Settings.BackupDir + "\"");
            }
            catch (Exception ex) { ShowToast(L.T("Папка не открылась: ", "The folder did not open: ") + ex.Message, ToastKind.Error); }
        }

        // ---------- auto-clean: its settings ----------

        void SetAutoClean(bool on)
        {
            Settings.AutoClean = on;
            if (on && Settings.LastAuto == DateTime.MinValue) Settings.LastAuto = DateTime.Now;
            // Start-with-Windows only exists to serve auto-clean.
            if (!on && (autostartGoal ?? Settings.Autostart)) SetAutostart(false);
            Settings.Save();
            UpdateTray();
            cleanPage.AutoCleanChanged();
            ShowToast(on ? L.T("Автоочистка включена. Закрытое окно останется в трее", "Auto-clean is on. A closed window stays in the tray")
                         : L.T("Автоочистка выключена", "Auto-clean is off"), ToastKind.Info);
        }

        void SetSchedule(Schedule s)
        {
            Settings.Schedule = s;
            Settings.Save();
            cleanPage.AutoCleanChanged();
        }

        /// <summary>What the switch was last set to while the task scheduler is still being asked.</summary>
        bool? autostartGoal;
        bool autostartRuns;

        void SetAutostart(bool on)
        {
            autostartGoal = on;
            if (autostartRuns) return;   // the running change looks at the goal again when it is done
            autostartRuns = true;
            var th = new Thread(() =>
            {
                string error = null;
                try { Autostart.Set(on); }
                catch (Exception ex) { error = ex.Message; }
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        autostartRuns = false;
                        if (error == null) { Settings.Autostart = on; Settings.Save(); }
                        else ShowToast(L.T("Не удалось изменить автозапуск: ", "Could not change start-up: ") + error, ToastKind.Error);
                        bool again = error == null && autostartGoal.HasValue && autostartGoal.Value != on;
                        bool goal = again && autostartGoal.Value;
                        autostartGoal = null;
                        if (again) SetAutostart(goal);
                        if (menu.IsOpen) menu.Refresh();
                    });
                }
                catch (InvalidOperationException) { }
            }) { IsBackground = false, Name = "autostart" };
            th.Start();
        }

        /// <summary>What this version added and where to find it (some of it shows only when it is needed).</summary>
        void ShowNews()
        {
            NewsForm.ShowFor(this);
        }

        void ShowMenu()
        {
            menu.Toggle();
            btnMenu.Open = menu.IsOpen;
        }

        // ---------- what waits for a restart (footer, amber) ----------

        List<string> waiting = new List<string>();
        bool noticeReading;

        /// <summary>Looks (off the UI thread) whether files of removed programs wait for a restart to go.</summary>
        void CheckNotice()
        {
            if (noticeReading || !IsHandleCreated || IsDisposed) return;
            noticeReading = true;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var now = PendingCheck.Waiting();
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        noticeReading = false;
                        waiting = now;
                        ShowNotice();
                    });
                }
                catch (InvalidOperationException) { }
            });
        }

        void ShowNotice()
        {
            bool show = waiting.Count > 0;
            if (show)
            {
                SetButton(btnNotice, L.T("Удалится после перезагрузки: ", "Goes after a restart: ") + waiting.Count);
                tip.SetToolTip(btnNotice, L.T("Файлы удалённых программ, которые были заняты. Нажмите, чтобы посмотреть список", "Files of removed programs that were in use. Click to see the list"));
            }
            if (show != btnNotice.Visible)
            {
                btnNotice.Visible = show;
                if (show) btnNotice.Appear();
            }
            LayoutFooter();
        }

        void NoticeClicked()
        {
            ThemedDialog.Info(this, L.T("Ждут перезагрузки", "Waiting for a restart"),
                L.T("Эти файлы были заняты, Windows удалит их при следующей перезагрузке. Перезагрузите компьютер, когда вам удобно:\n\n",
                    "These files were in use; Windows deletes them at the next restart. Restart the computer when it suits you:\n\n") +
                string.Join("\n", waiting.Take(15)) + (waiting.Count > 15 ? "\n…" : ""), false);
        }

        // ---------- window lifetime ----------

        protected override void SetVisibleCore(bool value)
        {
            if (!allowShow && value)
            {
                // Started with /tray: create the window (for BeginInvoke and messages) but keep it hidden.
                if (!IsHandleCreated) CreateHandle();
                value = false;
            }
            base.SetVisibleCore(value);
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            // Create every page's window now: background loads post back to them even while hidden.
            foreach (var p in pages) p.CreateControl();
            foreach (var p in pages)
            {
                IntPtr unused = p.Handle;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.ApplyTitleBar(Handle);
        }

        [DllImport("user32.dll")]
        static extern bool ShowWindow(IntPtr window, int how);

        /// <summary>Brings the window up from the taskbar the way it was: a maximised one stays maximised.</summary>
        void Unminimise()
        {
            if (WindowState == FormWindowState.Minimized) ShowWindow(Handle, 9 /* SW_RESTORE */);
            Activate();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (StartTab > 0)
            {
                // Opened on another tab (/tab:N): switch before the window appears, no transition.
                instantTab = true;
                tabBar.SelectedIndex = StartTab;
                instantTab = false;
            }
            // The first tab starts its work once the window is in: results landing mid-fade made it stutter.
            FadeIn(() => pages[currentTab].Activate());
            LoadRest();
        }

        bool restLoaded, warm;

        /// <summary>The other tabs load quietly once the window has settled, so they open ready (F5 reads a tab again).</summary>
        void LoadRest()
        {
            if (restLoaded) return;
            restLoaded = true;
            Anim.Delay(1500, () => appsPage.Preload());
            Anim.Delay(2600, () => browsersPage.Preload());
            Anim.Delay(1200, CheckNotice);
        }

        /// <summary>
        /// Every tab is built and painted once off-screen before the window shows: on the first visit that work
        /// (window handles, code compiled on first use) held the switch for a tenth of a second.
        /// </summary>
        void Warm()
        {
            if (warm) return;   // (back from the tray everything is compiled already)
            warm = true;
            foreach (var p in pages)
            {
                if (p.Visible) continue;
                Fresh(p);
                p.SendToBack();
                p.Visible = true;
                var picture = GdiBitmap.Snap(p);
                if (picture != null) picture.Dispose();
                p.Visible = false;
            }
        }

        void FadeIn(Action done = null)
        {
            Warm();
            // The first opacity change composes the layered window once, which is slow: pay for it
            // (and for the first paint) before the clock starts.
            WindowFx.Fade(this, 0.01);
            WindowFx.PaintNow(this);
            Anim.Run(this, 230, t => WindowFx.Fade(this, 0.01 + 0.99 * t), () =>
            {
                WindowFx.EndFade(this);
                if (done != null) done();
            });
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!exiting && e.CloseReason == CloseReason.UserClosing && Settings.AutoClean)
            {
                // Auto-clean needs the program running: closing the window only hides it to the tray.
                e.Cancel = true;
                HideToTray();
                return;
            }
            if ((e.CloseReason == CloseReason.UserClosing || e.CloseReason == CloseReason.ApplicationExitCall) && pages.Any(p => p.Working))
            {
                // Removals run inside this program: closing now would cut them off half-way.
                e.Cancel = true;
                exiting = false;
                ThemedDialog.Info(this, L.T("Подождите немного", "Please wait"),
                    L.T("Wisp Cleaner сейчас удаляет то, что вы выбрали. Если закрыть окно, работа прервётся на середине.\nОкно можно будет закрыть, как только она закончится. То, что можно прервать, прерывается кнопкой внизу окна.",
                        "Wisp Cleaner is removing what you chose right now. Closing the window would cut that off half-way.\nYou can close it as soon as it is done. What can be stopped is stopped with the button at the bottom of the window."), false);
                return;
            }
            base.OnFormClosing(e);
        }

        public bool CanStartOperation()
        {
            if (!autoRunning && !pages.Any(p => p.Working)) return true;
            ShowToast(L.T("Дождитесь окончания текущей операции", "Wait until the current operation finishes"), ToastKind.Info);
            return false;
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            autoTimer.Stop();
            if (tray != null) tray.Visible = false;
            base.OnFormClosed(e);
        }

        void HideToTray()
        {
            if (fading) return;
            fading = true;
            menu.Close();
            Anim.Run(this, 200, t => WindowFx.Fade(this, 1 - t), () =>
            {
                Hide();
                fading = false;
                if (!Settings.TrayHintShown && tray != null)
                {
                    Settings.TrayHintShown = true;
                    Settings.Save();
                    tray.ShowBalloonTip(5000, Name_,
                        L.T("Работает в трее для автоочистки. Выйти можно из меню значка.",
                            "Running in the tray for auto-clean. Exit from the icon's menu."), ToolTipIcon.Info);
                }
            });
        }

        public void ShowFromTray()
        {
            allowShow = true;
            if (fading)
            {
                // Asked back while fading out to the tray: the fade must not hide it after all.
                Anim.Cancel(this);
                fading = false;
                WindowFx.Fade(this, 1);
                WindowFx.EndFade(this);
            }
            if (!Visible)
            {
                Opacity = 0;
                Show();
                Unminimise();
                // (The first time OnShown has begun all of this.)
                if (restLoaded) FadeIn(() => pages[currentTab].Activate());
                CheckNotice();
            }
            Unminimise();
        }

        void ExitApp()
        {
            exiting = true;
            if (pages.Any(p => p.Working)) ShowFromTray();
            Close();
            if (exiting) Application.Exit();
        }

        /// <summary>A dialog holds this window: Windows switches it off, and Enabled does not know of it.</summary>
        bool DialogOpen { get { return IsHandleCreated && !IsWindowEnabled(Handle); } }
        [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr h);

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x7E /* WM_DISPLAYCHANGE */) { FitBuffer(); FitZoom(); }
            if (m.Msg == ShowMessage && ShowMessage != 0)
            {
                // wParam 1..4 also opens that tab (WispCleaner.exe /tab:N on a running instance).
                ShowFromTray();
                int tab = m.WParam.ToInt32();
                if (tab >= 1 && tab <= pages.Length) tabBar.SelectedIndex = tab - 1;
                return;
            }
            base.WndProc(ref m);
        }

        // ---------- layout ----------

        /// <summary>
        /// Free space at either side: on a wide window the content stays a column of a comfortable width in the middle,
        /// with the header and the footer in line with it.
        /// </summary>
        int Side { get { return Math.Max(0, (root.ClientSize.Width - S(2200)) / 2); } }

        void PlacePages()
        {
            var r = pageHost.ClientRectangle;
            r.Inflate(-Side, 0);
            foreach (var p in pages) if (p.Visible || !Page.Dragged && !Page.Jump) p.Bounds = r;
        }

        /// <summary>
        /// The size picked in the menu, as long as the layout fits the window at it. Otherwise it follows the window: a full
        /// screen decides how large the letters get (Full HD 1.15, 2K 1.35), and a window
        /// of medium size already has them, as soon as the whole layout fits it at that size. Only a small one goes down
        /// to 1. In steps of a hundredth: the interface grows with the border that is dragged, there is nothing left to
        /// change when it is let go.
        /// </summary>
        float ZoomFor(Size client)
        {
            float fit = Math.Min(client.Width / (900f * Theme.Dpi), client.Height / (560f * Theme.Dpi));
            if (Settings.UiSize > 0) return Math.Max(Theme.MinZoom, Math.Min(Settings.UiSize / 100f, Math.Max(1f, Down(fit))));
            var screen = Screen.FromControl(this).WorkingArea.Size;
            float full = 1 + (Math.Min(Math.Max(client.Width, screen.Width) / (1180f * Theme.Dpi), Math.Max(client.Height, screen.Height - 31 * Theme.Dpi) / (720f * Theme.Dpi)) - 1) * 0.42f;
            float raw = Math.Min(full, Math.Min(client.Width / (Broad * Theme.Dpi), client.Height / (640f * Theme.Dpi)));
            return Math.Max(1f, Math.Min(1.35f, Down(raw)));
        }

        /// <summary>So wide (and 640 high) every page has all of its buttons with their words beside each other.</summary>
        const float Broad = 1120;

        static float Down(float zoom) { return (float)Math.Floor(zoom * 100 + 0.001f) / 100; }

        protected override void OnResizeBegin(EventArgs e) { base.OnResizeBegin(e); Page.Dragged = true; }

        /// <summary>
        /// The size of the letters and the places change in one go, and what comes out is put on the screen as one picture:
        /// while the border is dragged, and when the window goes to the whole screen and back.
        /// </summary>
        protected override void OnResize(EventArgs e)
        {
            if (pages == null || !IsHandleCreated || WindowState == FormWindowState.Minimized || ClientSize.Width < 10) { base.OnResize(e); return; }
            bool jump = !Page.Dragged, seen = Visible && Opacity > 0;
            if (jump && ClientSize == sized) { base.OnResize(e); return; }
            sized = ClientSize;
            Page.Jump = jump;
            if (seen) Redraw(root, false);
            try
            {
                bool zoomed = BeginZoom(ZoomFor(ClientSize));
                base.OnResize(e);
                if (zoomed) EndZoom();
            }
            finally { if (seen) Redraw(root, true); }
            if (seen) Present();
            Page.Jump = false;
            if (jump) RestLater();
        }

        /// <summary>The size laid out last (back from the taskbar there is nothing to do).</summary>
        Size sized;

        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int m, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern IntPtr GetDCEx(IntPtr h, IntPtr region, uint flags);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("user32.dll")] static extern bool RedrawWindow(IntPtr h, IntPtr rect, IntPtr region, uint flags);

        static void Redraw(Control c, bool on) { SendMessage(c.Handle, 0x0B /* WM_SETREDRAW */, (IntPtr)(on ? 1 : 0), IntPtr.Zero); }

        /// <summary>
        /// The whole window drawn aside, then shown at once. (Left to themselves some thirty controls paint one after
        /// another, and between two refreshes of the screen half of them stand where they were.)
        /// </summary>
        void Present()
        {
            var size = root.Size;
            bool keep = Page.Dragged;
            var b = keep ? dragged : null;
            if (b != null && (b.Size.Width < size.Width || b.Size.Height < size.Height)) { b.Dispose(); b = dragged = null; }
            if (b == null)
            {
                // While the border is dragged one picture serves every step: a new one of eight megabytes each time cost
                // a good part of a refresh at 60 Hz, for memory Windows hands out page by page.
                var room = keep ? Screen.FromControl(this).Bounds.Size : size;
                b = GdiBitmap.Create(Math.Max(size.Width, room.Width), Math.Max(size.Height, room.Height));
                if (keep) dragged = b;
            }
            IntPtr dc = b == null ? IntPtr.Zero : GetDCEx(root.Handle, IntPtr.Zero, 0x2 /* DCX_CACHE: over the children as well */);
            if (dc == IntPtr.Zero)
            {
                if (b != null && !keep) b.Dispose();
                root.Invalidate(true);
                return;
            }
            b.Put(root, 0, 0, false);
            GdiBitmap.BitBlt(dc, 0, 0, size.Width, size.Height, b.Dc, 0, 0, GdiBitmap.SRCCOPY);
            ReleaseDC(root.Handle, dc);
            if (!keep) b.Dispose();
            RedrawWindow(root.Handle, IntPtr.Zero, IntPtr.Zero, 0x0008 | 0x0020 | 0x0080 /* valid, nothing to erase, all children */);
        }

        /// <summary>The picture the window is drawn into while its border is dragged; null otherwise.</summary>
        GdiBitmap dragged;

        /// <summary>(Moved to another screen without a new size: that one may be larger.)</summary>
        protected override void OnResizeEnd(EventArgs e)
        {
            base.OnResizeEnd(e);
            Page.Dragged = false;
            if (dragged != null) { dragged.Dispose(); dragged = null; }
            foreach (var p in pages) if (p.Visible) p.Fit();
            FitZoom(true);
            RestLater();
        }

        /// <summary>What is not in sight is laid out once the window stands. (A tab opened earlier: then.)</summary>
        void RestLater()
        {
            Anim.Run(restKey, 320, t => { }, () =>
            {
                if (Page.Dragged || IsDisposed) return;
                foreach (var p in pages) Fresh(p);
                PlacePages();
                foreach (var p in pages) { p.Rest(); p.Fit(); }
            }, t => t);
        }

        readonly object restKey = new object();

        /// <summary>The size for this window, now. softly: the old size grows or shrinks into it.</summary>
        void FitZoom(bool softly = false)
        {
            if (WindowState == FormWindowState.Minimized || ClientSize.Width < 10 || pages == null) return;
            float z = ZoomFor(ClientSize);
            if (Math.Abs(z - Theme.Zoom) <= 0.001f) return;
            if (!softly) { ApplyZoom(z); return; }
            Transition.FinishAll();
            Grow(z);
        }

        /// <summary>The same window with larger or smaller letters: everything grows into it.</summary>
        void Grow(float zoom)
        {
            float was = Theme.Zoom;
            Transition.Reflow(root, () => ApplyZoom(zoom, true), () => Theme.Zoom / was, () => new Rectangle(header.Left, header.Top, tabBar.Left, header.Height));
        }

        /// <summary>Switches every control to the new zoom: fonts, sizes, then the layout.</summary>
        /// <param name="fading">A picture of the whole window is over it: that one is to stay.</param>
        void ApplyZoom(float zoom, bool fading = false)
        {
            Page.Jump = true;
            if (BeginZoom(zoom, fading)) { EndZoom(); RestLater(); }
            Page.Jump = false;
        }

        /// <summary>Fonts and sizes of what is in sight; nothing is placed yet.</summary>
        bool BeginZoom(float zoom, bool fading = false)
        {
            if (!Theme.SetZoom(zoom)) return false;
            // Running transitions hold pictures of the old layout.
            if (!fading) Transition.FinishAll();
            root.SuspendLayout();
            foreach (Control c in new Control[] { header, footer, toast, menu }) Rescale(c);
            foreach (var p in pages) if (p.Visible) Rescale(p);
            header.Height = S(56);
            tabBar.Height = header.Height;
            footer.Height = S(FooterH);
            return true;
        }

        void EndZoom()
        {
            root.ResumeLayout(true);
            PlacePages();
            LayoutHeader();
            LayoutFooter();
            foreach (var p in pages) if (p.Visible) { p.ApplyScale(); p.Scaled = Theme.Zoom; }
            toast.Reposition(ToastAnchor());
            root.Invalidate(true);
        }

        /// <summary>A page that was out of sight while the size changed gets it now.</summary>
        static void Fresh(Page p)
        {
            if (p.Scaled == Theme.Zoom) return;
            p.Scaled = Theme.Zoom;
            Rescale(p);
            p.ApplyScale();
        }

        static void Rescale(Control c)
        {
            foreach (Control child in c.Controls) Rescale(child);
            var f = Theme.Remap(c.Font);
            if (f != c.Font) c.Font = f;
            var s = c as IScalable;
            if (s != null && !(c is Page)) s.ApplyScale();
        }

        void LayoutHeader()
        {
            titleWidth = TextDraw.MeasureText(Name_, Theme.TitleFont, Size.Empty, TextFormatFlags.NoPadding).Width + S(4);
            tabBar.Location = new Point(Side + S(58) + titleWidth + S(20), 0);
            // The tabs are written like the modes in "Tuning". A narrow window: first the menu's word goes, then the
            // names get smaller, then they become icons. Nothing overlaps.
            int right = header.Width - Side - S(16), room = 0;
            foreach (var letters in new[] { Theme.LeadBold, Theme.UiBold })
            {
                tabBar.Write(letters);
                btnMenu.Write(letters);
                btnMenu.Compact = tabBar.Left + tabBar.FullWidth + S(24) > right - btnMenu.FullWidth;
                btnMenu.Location = new Point(right - btnMenu.Width, (header.Height - btnMenu.Height) / 2);
                room = btnMenu.Left - S(24) - tabBar.Left;
                if (tabBar.FullWidth <= room) break;
            }
            tabBar.Compact = tabBar.FullWidth > room;
            tabBar.Span = room;
            header.Invalidate();
        }

        Size footerSize;

        void LayoutFooter()
        {
            // (Another window size: all at once. Something came or went in the footer: the line gives way smoothly.)
            bool same = footerSize == footer.Size;
            footerSize = footer.Size;
            int left = Side + S(18);
            int right = footer.Width - Side - S(18);
            if (btnNotice.Visible)
            {
                btnNotice.Location = new Point(footer.Width - Side - btnNotice.Width - S(10), (footer.Height - btnNotice.Height) / 2);
                right = btnNotice.Left - S(10);
            }
            // The bar at the right, the stop button left of it: the status line keeps its width whether they show
            // or not, so its text never jumps.
            // Long enough to see it move, short enough to leave the words their half.
            taskBar.Size = new Size(Math.Max(S(150), Math.Min(S(420), (right - left) * 3 / 10)), S(28));
            taskBar.Location = new Point(right - taskBar.Width, (footer.Height - taskBar.Height) / 2);
            btnStop.Location = new Point(taskBar.Left - S(16) - btnStop.Width, (footer.Height - btnStop.Height) / 2);
            // Nothing runs: the line has the whole footer (a change of its width moves no word, it starts at the left).
            Glide.To(status, new Rectangle(left, 0, Math.Max(S(100), (taskBar.Seen || btnStop.Visible ? btnStop.Left - S(12) : right) - left), footer.Height), same);
        }

        Point ToastAnchor()
        {
            return new Point(root.ClientSize.Width - Side - S(28), footer.Top - S(14));
        }

        public void ShowToast(string text, ToastKind kind)
        {
            toast.Show(text, kind, ToastAnchor());
        }

        /// <summary>The newest running job the person started (quiet ones never show), or null.</summary>
        Activity Current
        {
            get
            {
                for (int i = tasks.Count - 1; i >= 0; i--) if (!tasks[i].Quiet) return tasks[i];
                return null;
            }
        }

        const int FooterH = 52;
        string lastJob;
        double jobSeen;
        int statusTab = -1;

        public void UpdateStatus()
        {
            if (pages == null) return;
            // What runs now, whichever tab it belongs to; otherwise the open tab's own line.
            var cur = Current;
            // A job of a moment (the settings are read again) is not announced, and between two steps the last one's words stay.
            bool worth = cur != null && (cur.CancelAsked || Anim.Now - cur.Began > TaskBar.Short);
            if (worth && cur.Text != null) { lastJob = cur.Text; jobSeen = Anim.Now; }
            bool after = lastJob != null && Anim.Now - jobSeen < 900;
            bool other = statusTab != tabBar.SelectedIndex;
            statusTab = tabBar.SelectedIndex;
            status.SetText(after ? lastJob : pages[tabBar.SelectedIndex].Status, other && !after);
            if (cur != null) Taskbar.Progress(this, cur.Value);
            bool stop = worth && cur.CanCancel;
            if (stop && (!btnStop.Visible || btnStop.Leaving)) btnStop.Appear();
            else if (!stop) btnStop.Vanish();
        }

        public Activity BeginTask(string text, int stages = 1, int expectMs = 15000, Func<bool> cancel = null, bool quiet = false)
        {
            var a = new Activity(text, stages, expectMs, cancel) { Quiet = quiet };
            if (!quiet && !tasks.Any(t => !t.Quiet))
            {
                runFailed = runStopped = false;
                runSince = DateTime.UtcNow;
            }
            if (tasks.Count == 0)
            {
                // A removal half done must not be cut by sleep.
                KeepAwake.Set(true);
                footerTimer.Start();
            }
            tasks.Add(a);
            if (!quiet) taskBar.Begin();
            UpdateStatus();
            return a;
        }

        public void EndTask(Activity a, bool ok = true)
        {
            if (a == null || a.Ended) return;
            a.Ended = true;
            tasks.Remove(a);
            if (!a.Quiet)
            {
                // Stopped by the person: not a failure (no red), but no tick either.
                if (a.CancelAsked) runStopped = true;
                else if (!ok) runFailed = true;
            }
            // The bar ends with the last job the person started; quiet ones may go on behind it.
            if (!a.Quiet && !tasks.Any(t => !t.Quiet))
            {
                taskBar.Finish(!runFailed, runStopped && !runFailed);
                // The taskbar button: red for a moment after a failure, otherwise cleared.
                if (runFailed)
                {
                    Taskbar.Progress(this, 1, true);
                    Anim.Delay(2500, () => { if (Current == null) Taskbar.Progress(this, -1); });
                }
                else Taskbar.Progress(this, -1);
                if (!runStopped && DateTime.UtcNow - runSince > TimeSpan.FromSeconds(10)) Taskbar.Flash(this);
                runFailed = runStopped = false;
                CheckNotice();
            }
            if (tasks.Count == 0)
            {
                KeepAwake.Set(false);
                footerTimer.Stop();
                Anim.Delay(950, () => { if (!IsDisposed) UpdateStatus(); });
            }
            UpdateStatus();
        }

        public void OpenTab(int index)
        {
            menu.Close();
            if (tabBar.SelectedIndex != index) tabBar.SelectedIndex = index;
        }

        // ---------- tabs ----------

        void OnTabChanged()
        {
            int idx = tabBar.SelectedIndex;
            currentTab = idx;
            Action show = () =>
            {
                Fresh(pages[idx]);
                PlacePages();
                for (int i = 0; i < pages.Length; i++) pages[i].Visible = i == idx;
            };
            if (instantTab) show();
            // (The tab underline slides for as long.)
            else Transition.Through(pageHost, show, tabBar.Side, true);
            pages[idx].Activate();
            UpdateStatus();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.F5) { pages[currentTab].RefreshData(); e.Handled = true; }
            else if (e.KeyCode == Keys.F && e.Control) { pages[currentTab].FocusSearch(); e.Handled = true; }
            else if (e.Control && e.KeyCode >= Keys.D1 && e.KeyCode < Keys.D1 + pages.Length)
            {
                OpenTab(tabBar.At(e.KeyCode - Keys.D1));
                e.Handled = true;
            }
        }

        // ---------- tray and auto-clean ----------

        void UpdateTray()
        {
            if (Settings.AutoClean && tray == null)
            {
                tray = new NotifyIcon
                {
                    Icon = new Icon(Logo.AppIcon, SystemInformation.SmallIconSize),
                    Text = Name_,
                    ContextMenuStrip = trayMenu,
                    Visible = true,
                };
                tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) ShowFromTray(); };
            }
            else if (!Settings.AutoClean && tray != null)
            {
                tray.Visible = false;
                var icon = tray.Icon;
                tray.Dispose();
                if (icon != null) icon.Dispose();
                tray = null;
            }
        }

        static bool AutoCleanDue()
        {
            if (!Settings.AutoClean) return false;
            var now = DateTime.Now;
            // (A clock set back must not put the next clean off for years.)
            Func<DateTime, TimeSpan, bool> passed = (last, wait) => now - last >= wait || last > now;
            switch (Settings.Schedule)
            {
                case Schedule.Daily: return passed(Settings.LastAuto, TimeSpan.FromDays(1));
                case Schedule.Weekly: return passed(Settings.LastAuto, TimeSpan.FromDays(7));
                default:
                    if (!passed(Settings.LastLowSpace, TimeSpan.FromHours(6))) return false;
                    try { return new DriveInfo(Drives.Chosen.Length > 0 ? Drives.Chosen : CleanCatalog.SystemDrive).AvailableFreeSpace < Settings.ThresholdGb * 1073741824L; }
                    catch { return false; }
            }
        }

        void RunAutoClean(bool manual)
        {
            // Not beside a clean or a removal the person started: the timer asks again in a minute.
            // Nor while a window asks the person something: what they agree to may be a removal.
            if (autoRunning || cleanPage.Busy || pages.Any(p => p.Working) || !manual && DialogOpen) return;
            autoRunning = true;
            // The person did not start it: it takes the footer only when asked for from the tray's menu.
            var task = BeginTask(L.T("Автоочистка…", "Auto-clean…"), 1, 20000, null, !manual);
            var th = new Thread(() =>
            {
                CleanResult r = null;
                try { r = Cleaner.RunUnattended(); }
                catch { }
                try
                {
                    BeginInvoke((MethodInvoker)delegate { AutoCleanDone(r, manual, task); });
                }
                catch (InvalidOperationException) { }
            }) { IsBackground = true, Priority = ThreadPriority.BelowNormal };
            th.SetApartmentState(ApartmentState.STA);
            th.Start();
        }

        void AutoCleanDone(CleanResult r, bool manual, Activity task)
        {
            autoRunning = false;
            EndTask(task, r != null);
            if (Settings.Schedule == Schedule.LowSpace) Settings.LastLowSpace = DateTime.Now;
            Settings.LastAuto = DateTime.Now;
            Settings.Save();
            long freed = r != null ? r.Freed : 0;
            if (freed > 0) History.Add(HistoryKind.Auto, freed, string.Join(", ", r.Items));
            string text = freed > 0
                ? L.T("Автоочистка: освобождено ", "Auto-clean: freed ") + L.Size(freed)
                : L.T("Автоочистка: мусора не найдено", "Auto-clean: no junk found");
            if (r == null) text = L.T("Автоочистка не удалась", "Auto-clean failed");
            // (A clean that found nothing is no news: once a day a message about it only disturbs.)
            if (tray != null && !Visible && (manual || freed > 0)) tray.ShowBalloonTip(4000, Name_, text, ToolTipIcon.Info);
            if (Visible) ShowToast(text, r == null ? ToastKind.Error : freed > 0 ? ToastKind.Success : ToastKind.Info);
            cleanPage.AfterAutoClean();
        }
    }
}
