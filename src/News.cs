using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace Wisp
{
    /// <summary>"What's new": what this version added and where to find it, each with its sign, all of it seen at once.</summary>
    class NewsForm : ThemedWindow
    {
        class Item { public string Sign, Title, Text; }

        NewsForm() : base(L.T("Что нового в ", "What's new in ") + typeof(NewsForm).Assembly.GetName().Version.ToString(2), new Size(S(860), S(640)))
        {
            MaximizeBox = false;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            var view = new Sheet(new[]
            {
                New("@layout", L.T("Новый вид", "A new look"), L.T("Крупнее и понятнее. Размер букв следует за окном или задаётся в меню.", "Larger and clearer. The size follows the window or is set in the menu.")),
                New("@menu", L.T("Меню", "Menu"), L.T("Справа вверху: язык, тема, автоочистка, журнал. Изменения видны сразу.", "At the top right: language, theme, auto-clean, journal. Changes show at once.")),
                New("@disk", L.T("Диск для очистки", "The drive to clean"), L.T("Щёлкните строку с диском под кругом: все диски сразу или один. Сетевые не трогаются.", "Click the drive line under the ring: all drives or one. Network drives are never touched.")),
                New("@windows", L.T("Приложения Microsoft Store", "Microsoft Store apps"), L.T("Удаляются сразу у всех пользователей и не возвращаются новым. У одного — в меню правой кнопки.", "Removed for every user at once and not given to new ones. For one person: the right-click menu.")),
                New("@bolt", L.T("Следы программ", "Traces of programs"), L.T("После удаления ищутся и службы, задачи, правила брандмауэра, пункты меню, строки PATH.", "After a removal services, tasks, firewall rules, menu items and PATH entries are looked for as well.")),
                New("@folder", L.T("Папки", "Folders"), L.T("Вкладка «Файлы»: что занимает место на диске. Кнопка «Войти в папку» показывает, что внутри.", "Files tab: what takes the space. The \"Go into the folder\" button shows what is inside.")),
                New("@shield", L.T("Исключения", "Exclusions"), L.T("Папки, которые нельзя трогать ни очистке, ни поиску файлов. Список — в меню.", "Folders neither cleaning nor the file search may touch. The list is in the menu.")),
                New("@layers", L.T("Хранилище компонентов", "Component store"), L.T("Старые версии обновлений убирает сама Windows. Вкладка «Очистка», раздел обновлений.", "Windows itself removes old versions of updates. Clean tab, the updates section.")),
            }) { Dock = DockStyle.Fill };
            Body.Controls.Add(view);
            AddButton(L.T("Понятно", "Got it"), "", ButtonKind.Primary, DialogResult.OK);
            // As tall as its text takes: a dialog has no empty room at its end.
            ClientSize = new Size(ClientSize.Width, Math.Min(ClientSize.Height, view.Needed(ClientSize.Width - Body.Padding.Horizontal) + Body.Padding.Vertical + Footer.Height));
        }

        static Item New(string sign, string title, string text) { return new Item { Sign = sign, Title = title, Text = text }; }

        public static void ShowFor(IWin32Window owner)
        {
            using (var f = new NewsForm()) f.ShowDialog(owner);
        }

        /// <summary>The items in two columns on cards.</summary>
        class Sheet : SkinControl
        {
            const TextFormatFlags Wrap = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
            readonly Item[] items;

            public Sheet(Item[] items)
            {
                this.items = items;
                SetStyle(ControlStyles.Selectable, false);
            }

            public override string AccessName { get { return string.Join(". ", items.Select(i => i.Title + ": " + i.Text)); } }

            int TextWidth(int card) { return card - S(84); }

            public int CardHeight(int width)
            {
                int card = (width - S(10)) / 2;
                return S(40) + S(14) + items.Max(i => TextDraw.MeasureText(i.Text, Theme.UiFont, new Size(TextWidth(card), 0), Wrap).Height);
            }

            public int Needed(int width) { int rows = (items.Length + 1) / 2; return rows * CardHeight(width) + (rows - 1) * S(10); }

            protected override void OnPaint(PaintEventArgs e)
            {
                var p = Theme.Current;
                var g = e.Graphics;
                g.Clear(ParentBg);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                int w = (Width - S(10)) / 2, h = CardHeight(Width);
                for (int i = 0; i < items.Length; i++)
                {
                    var it = items[i];
                    int x = i % 2 * (w + S(10)), y = i / 2 * (h + S(10));
                    Theme.FillRound(g, p.Surface, new RectangleF(x, y, w, h), S(10));
                    var tile = new RectangleF(x + S(14), y + S(14), S(40), S(40));
                    Theme.FillRound(g, Signs.Tile(p.Surface, p.Accent, 1), tile, S(10));
                    Signs.Draw(g, it.Sign, new PointF(tile.X + tile.Width / 2, tile.Y + tile.Height / 2), S(Signs.InTile), p.Accent);
                    int tx = x + S(68);
                    TextDraw.DrawText(g, it.Title, Theme.UiBold, new Rectangle(tx, y + S(12), TextWidth(w), S(22)), p.Text, TextLeft);
                    TextDraw.DrawText(g, it.Text, Theme.UiFont, new Rectangle(tx, y + S(36), TextWidth(w), h - S(40)), p.TextDim, Wrap);
                }
            }
        }
    }
}
