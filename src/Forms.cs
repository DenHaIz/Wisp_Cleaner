using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Wisp
{
    /// <summary>The journal: when, what kind, how much was freed.</summary>
    class HistoryForm : ThemedWindow
    {
        readonly ThemedListView lv = new ThemedListView { Dock = DockStyle.Fill, MultiSelect = false };
        readonly StatusText summary = new StatusText();
        readonly FlatButton btnClear;

        HistoryForm() : base(L.T("Журнал очисток", "Cleaning journal"), new Size(Theme.S(860), Theme.S(560)))
        {
            lv.Columns.Add(L.T("Когда", "When"), S(150));
            lv.Columns.Add(L.T("Что", "What"), S(130));
            lv.Columns.Add(L.T("Освобождено", "Freed"), S(120));
            lv.Columns.Add(L.T("Подробности", "Details"), S(400));
            lv.ColumnWeights = new[] { 0.19f, 0.16f, 0.14f, 0.51f };
            lv.ColumnMins = new[] { 120, 100, 100, 140 };
            lv.IconColumn = false;
            lv.Numeric = new[] { false, false, true, false };
            lv.ListViewItemSorter = null;
            lv.SortEnabled = false;
            lv.EmptyText = L.T("Очисток ещё не было", "No clean-ups yet");
            lv.EmptyGlyph = "@history";
            var frame = new ListFrame { Dock = DockStyle.Fill, BackColor = Theme.Current.Surface };
            frame.Controls.Add(lv);
            Body.Controls.Add(frame);
            AddButton(L.T("Закрыть", "Close"), "", ButtonKind.Normal, DialogResult.OK);
            btnClear = new FlatButton(L.T("Очистить журнал", "Clear the journal"), "@trash", ButtonKind.Ghost);
            btnClear.Width = btnClear.PreferredWidth;
            btnClear.Click += (s, e) => Clear();
            Footer.Controls.Add(btnClear);
            Footer.Controls.Add(summary);
            Footer.Resize += (s, e) => LayoutFooter();
            Fill();
            LayoutFooter();
        }

        void LayoutFooter()
        {
            btnClear.Location = new Point(S(16), (Footer.Height - btnClear.Height) / 2);
            summary.SetBounds(btnClear.Right + S(16), btnClear.Top, Math.Max(S(40), Footer.Width - S(160) - btnClear.Right - S(16)), btnClear.Height);
        }

        void Fill()
        {
            lv.BeginUpdate();
            lv.Items.Clear();
            lv.ResetRowStates();
            lv.Items.AddRange(History.Load().Select(e => new ListViewItem(new[] { e.When.ToString("g", L.Culture), e.KindText, L.Size(e.Bytes), e.Details })
            {
                Tag = new TextRow { Kind = e.Bytes > 0 ? RowKind.Normal : RowKind.Dim }
            }).ToArray());
            lv.EndUpdate();
            lv.Refit();
            summary.SetText(L.T("Всего освобождено: ", "Freed in total: ") + L.Size(History.TotalFreed()));
            btnClear.Enabled = lv.Items.Count > 0;
        }

        void Clear()
        {
            if (!ThemedDialog.Confirm(this, L.T("Очистить журнал", "Clear the journal"),
                    L.T("Удалить все записи журнала?\nСчётчик освобождённого места останется.", "Delete every entry of the journal?\nThe total of freed space stays."),
                    L.T("Очистить", "Clear"), "@trash", true)) return;
            if (!History.Clear())
                ThemedDialog.Info(this, L.T("Журнал не удалён", "The journal was not deleted"), L.T("Файл журнала занят или защищён:\n", "The journal's file is in use or protected:\n") + Settings.LogPath, true);
            Transition.CrossFade(lv, Fill, 200);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            lv.Refit();
        }

        public static void ShowFor(IWin32Window owner)
        {
            using (var f = new HistoryForm()) f.ShowDialog(owner);
        }
    }

    /// <summary>The folders that neither cleaning nor the file search touches.</summary>
    class ExcludedForm : ThemedWindow
    {
        readonly ThemedListView lv = new ThemedListView { Dock = DockStyle.Fill };
        readonly FlatButton btnAdd, btnRemove;
        readonly List<string> folders = new List<string>(Settings.Excluded);
        bool changed;

        class Row : IRowInfo
        {
            public string Folder;
            public bool Missing;
            public RowKind RowKind { get { return Missing ? RowKind.Dim : RowKind.Normal; } }
            public string Sign { get { return "@folder"; } }
            public int Dot { get { return 0; } }
        }

        ExcludedForm() : base(L.T("Исключения", "Exclusions"), new Size(Theme.S(720), Theme.S(460)))
        {
            var head = new SmoothLabel
            {
                Dock = DockStyle.Top, Height = S(58), ForeColor = Theme.Current.TextDim, BackColor = Theme.Current.Bg, UseMnemonic = false,
                Text = L.T("Эти папки не трогают ни очистка, ни автоочистка, ни поиск файлов — со всем, что внутри.\nСписок следов при удалении программ это не ограничивает: там вы отмечаете всё сами.",
                           "Cleaning, auto-clean and the file search leave these folders alone, with everything inside.\nTraces found when removing programs are not limited by it: there you tick everything yourself."),
            };
            lv.Columns.Add(L.T("Папка", "Folder"), S(600));
            lv.ListViewItemSorter = null;
            lv.SortEnabled = false;
            lv.EmptyGlyph = "@shield";
            lv.EmptyText = L.T("Исключений нет. Добавьте папку, которую нельзя трогать", "No exclusions. Add a folder that must not be touched");
            lv.SelectedIndexChanged += (s, e) => btnRemove.Enabled = lv.SelectedItems.Count > 0;
            lv.KeyDown += (s, e) => { if (e.KeyCode == Keys.Delete) RemoveSelected(); };
            var frame = new ListFrame { Dock = DockStyle.Fill, BackColor = Theme.Current.Surface };
            frame.Controls.Add(lv);
            Body.Controls.Add(frame);
            Body.Controls.Add(head);
            head.FitHeight();
            AddButton(L.T("Готово", "Done"), "", ButtonKind.Primary, DialogResult.OK);
            btnAdd = new FlatButton(L.T("Добавить папку…", "Add a folder…"), "@folder");
            btnAdd.Click += (s, e) => Add();
            btnRemove = new FlatButton(L.T("Убрать из списка", "Take off the list"), "@close", ButtonKind.Ghost) { Enabled = false };
            btnRemove.Click += (s, e) => RemoveSelected();
            int x = S(16);
            foreach (var b in new[] { btnAdd, btnRemove })
            {
                b.Width = b.PreferredWidth;
                b.Location = new Point(x, (Footer.Height - b.Height) / 2);
                x = b.Right + S(8);
                Footer.Controls.Add(b);
            }
            Fill();
        }

        void Fill()
        {
            lv.BeginUpdate();
            lv.Items.Clear();
            lv.ResetRowStates();
            foreach (string f in folders)
            {
                bool there;
                try { there = Directory.Exists(f); } catch { there = false; }
                lv.Items.Add(new ListViewItem(f + (there ? "" : L.T("  (сейчас нет на диске)", "  (not on the disk now)"))) { Tag = new Row { Folder = f, Missing = !there } });
            }
            lv.EndUpdate();
            lv.Refit();
            btnRemove.Enabled = lv.SelectedItems.Count > 0;
        }

        void Add()
        {
            string dir = FolderPicker.Pick(this, L.T("Папка, которую нельзя трогать", "A folder that must not be touched"), "");
            if (string.IsNullOrEmpty(dir)) return;
            if (!Put(folders, dir))
            {
                ThemedDialog.Info(this, L.T("Уже в списке", "Already on the list"), L.T("Эта папка или папка над ней уже исключена:\n", "This folder or one above it is excluded already:\n") + dir, false);
                return;
            }
            Save();
        }

        void RemoveSelected()
        {
            var gone = lv.SelectedItems.Cast<ListViewItem>().Select(i => ((Row)i.Tag).Folder).ToList();
            if (gone.Count == 0) return;
            folders.RemoveAll(gone.Contains);
            Save();
        }

        void Save()
        {
            changed = true;
            Settings.Excluded = folders.ToArray();
            Settings.Save();
            Transition.CrossFade(lv, Fill, 160);
        }

        /// <summary>Adds a folder; those inside it go, they are covered. False when it is covered already.</summary>
        static bool Put(List<string> list, string dir)
        {
            if (list.Any(f => FileOps.IsUnder(dir, f))) return false;
            list.RemoveAll(f => FileOps.IsUnder(f, dir));
            list.Add(dir);
            return true;
        }

        /// <summary>Excludes one folder right away (the context menu of a list); false when it is excluded already.</summary>
        public static bool Exclude(string dir)
        {
            var list = new List<string>(Settings.Excluded);
            if (!Put(list, dir)) return false;
            Settings.Excluded = list.ToArray();
            Settings.Save();
            return true;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            lv.Refit();
        }

        /// <summary>True when the list was changed.</summary>
        public static bool ShowFor(IWin32Window owner)
        {
            using (var f = new ExcludedForm())
            {
                f.ShowDialog(owner);
                return f.changed;
            }
        }
    }
}
