using System;
using System.Windows.Forms;

namespace Wisp
{
    /// <summary>What a page can ask of the main window.</summary>
    interface IHost
    {
        Form Window { get; }
        void ShowToast(string text, ToastKind kind);
        void UpdateStatus();
        /// <summary>
        /// A job starts: the footer shows its text and a bar that fills as it goes (stages: how many steps; expectMs:
        /// how long a step whose share is unknown usually takes); cancel (null: cannot be stopped) is the footer's
        /// stop button, returning false when the person changes their mind. UI thread; the Activity itself is set
        /// from any thread.
        /// </summary>
        /// quiet: a background job the person did not start (a tab reading ahead): it never takes the footer from one they did.
        Activity BeginTask(string text, int stages = 1, int expectMs = 15000, Func<bool> cancel = null, bool quiet = false);
        /// <summary>The job ended (a second call does nothing): the bar ends with a tick, or red when ok is false.</summary>
        void EndTask(Activity a, bool ok = true);
        void OpenTab(int index);
        /// <summary>False (with a hint to the person) while another clean, removal or deletion is running.</summary>
        bool CanStartOperation();
        /// <summary>The main menu (auto-clean is set there).</summary>
        void OpenMenu();
        /// <summary>The folders to leave alone changed: what was counted is counted again.</summary>
        void ExclusionsChanged();
    }

    /// <summary>One tab of the main window.</summary>
    abstract class Page : BufferedPanel, IScalable
    {
        /// <summary>The window's border is being dragged: only what is in sight is laid out, the rest follows at the end (<see cref="Rest"/>).</summary>
        internal static bool Dragged;
        /// <summary>The window goes to another size at once (the whole screen and back): things stand at their places, Windows does the movement.</summary>
        internal static bool Jump;
        /// <summary>The zoom its controls have.</summary>
        internal float Scaled = Theme.Zoom;
        /// <summary>Lays out what was left out meanwhile.</summary>
        public virtual void Rest() { }
        /// <summary>The rows of its lists to the height they have now.</summary>
        public void Fit() { Fit(this); }
        static void Fit(Control c)
        {
            var list = c as ThemedListView;
            if (list != null) { list.FitRows(); return; }
            foreach (Control child in c.Controls) Fit(child);
        }
        protected static bool Now(Control c) { return !Dragged || c.Visible; }

        /// <summary>Re-applies sizes set in design pixels and lays the page out again.</summary>
        public virtual void ApplyScale() { }

        protected readonly IHost Host;
        bool activated;

        protected Page(IHost host)
        {
            Host = host;
        }

        protected static int S(int v) { return Theme.S(v); }

        public virtual void ApplyTheme()
        {
            BackColor = Theme.Current.Bg;
            foreach (Control c in Controls)
            {
                var card = c as Card;
                if (card != null) card.ApplyTheme();
            }
        }

        public abstract void ApplyLanguage();

        /// <summary>Called every time the tab is shown; the first time also starts loading.</summary>
        public void Activate()
        {
            if (!activated)
            {
                activated = true;
                FirstActivate();
            }
            OnActivated();
        }

        /// <summary>Starts the first load in the background before the tab is opened, so it opens ready.</summary>
        public void Preload()
        {
            if (activated) return;
            activated = true;
            FirstActivate();
        }

        protected virtual void FirstActivate() { }
        protected virtual void OnActivated() { }

        /// <summary>It is deleting or removing something now: one such job at a time, and the window is not closed over it.</summary>
        public virtual bool Working { get { return false; } }

        public virtual string Status { get { return ""; } }
        public virtual void RefreshData() { }
        public virtual void FocusSearch() { }

        /// <summary>Runs on the UI thread and waits; ignored once the window is gone.</summary>
        protected void RunUI(System.Action a)
        {
            try
            {
                if (IsHandleCreated && !IsDisposed) Invoke((MethodInvoker)delegate
                {
                    // Thrown inside Invoke, it would come back on the background thread and end the process.
                    try { a(); }
                    catch (System.Exception ex) { Application.OnThreadException(ex); }
                });
            }
            catch (System.ObjectDisposedException) { }
            catch (System.InvalidOperationException) { }
        }

        /// <summary>Runs on the UI thread, waits and returns the answer (false once the window is gone).</summary>
        protected bool AskUI(System.Func<bool> ask)
        {
            bool answer = false;
            RunUI(() => answer = ask());
            return answer;
        }

        /// <summary>Queues to the UI thread without waiting.</summary>
        protected void Post(System.Action a)
        {
            try
            {
                if (IsHandleCreated && !IsDisposed) BeginInvoke((MethodInvoker)delegate { a(); });
            }
            catch (System.InvalidOperationException) { }
        }

        protected static FlatButton Button(string glyph, ButtonKind kind = ButtonKind.Normal)
        {
            return new FlatButton("", glyph, kind);
        }

        protected static void SetButton(FlatButton b, string text)
        {
            b.AltText = null;
            b.Text = text;
            b.Width = b.PreferredWidth;
        }

        /// <summary>
        /// A button that counts what is ticked: as wide as it gets with the largest count from the start, in either language,
        /// so that a tick moves nothing beside it. (counts: the longest tails it gets.)
        /// </summary>
        protected static void Reserve(FlatButton b, string ru, string en, params string[] counts)
        {
            var all = new System.Collections.Generic.List<string>();
            foreach (string c in counts) { all.Add(ru + c); all.Add(en + c); }
            b.Captions = all.ToArray();
        }

        /// <summary>A caption with a changing tail (a count): as wide as in the wider language, so nothing moves on a language switch.</summary>
        protected static void SetButton(FlatButton b, string ru, string en, string tail)
        {
            b.AltText = (L.En ? ru : en) + tail;
            b.Text = L.T(ru, en) + tail;
            b.Width = b.PreferredWidth;
        }
    }
}
