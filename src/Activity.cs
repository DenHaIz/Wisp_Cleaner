using System;

namespace Wisp
{
    /// <summary>
    /// One running job the footer shows: what it does right now (a stage of how many), how far it is, and how to
    /// stop it. Set from any thread; the footer reads it a few times a second. A stage whose share is not known
    /// creeps towards its end at the pace it is expected to take, so the bar never stands still and never
    /// runs ahead of the work.
    /// </summary>
    class Activity
    {
        readonly object sync = new object();
        string text;
        int stage, stages;
        float part = -1;
        int expectMs;
        DateTime since = DateTime.UtcNow;
        Func<bool> cancel;
        volatile bool cancelAsked, asking;

        public Activity(string text, int stages, int expectMs, Func<bool> cancel)
        {
            this.text = text;
            this.stages = Math.Max(1, stages);
            this.expectMs = Math.Max(1000, expectMs);
            this.cancel = cancel;
        }

        public readonly double Began = Anim.Now;

        /// <summary>A background job the person did not start: shown only when nothing else runs.</summary>
        public bool Quiet;

        /// <summary>Ended: EndTask was called (a second call does nothing).</summary>
        public bool Ended { get; internal set; }

        /// <summary>What it does now ("Скачиваю 2 из 5: …"); null: the tab's own status line is shown.</summary>
        public string Text { get { lock (sync) return text; } }

        public bool CanCancel { get { lock (sync) return cancel != null && !cancelAsked && !asking && !Ended; } }
        public bool CancelAsked { get { return cancelAsked; } }

        /// <summary>Moves on to stage index (from 0) with its own text and expected length; its share starts unknown.</summary>
        public void Stage(int index, string text, int expectMs = 0)
        {
            lock (sync)
            {
                stage = Math.Max(stage, Math.Min(index, stages - 1));   // never back
                part = -1;
                if (text != null && !cancelAsked) this.text = text;
                if (expectMs > 0) this.expectMs = expectMs;
                since = DateTime.UtcNow;
            }
        }

        /// <summary>How far the current stage is (0..1), and optionally what it does now.</summary>
        public void Progress(float fraction, string text = null)
        {
            lock (sync)
            {
                part = Math.Max(0, Math.Min(1, fraction));
                if (text != null && !cancelAsked) this.text = text;
            }
        }

        /// <summary>Only the text changes.</summary>
        public void Say(string text)
        {
            lock (sync) if (!cancelAsked) this.text = text;
        }

        /// <summary>The person called it off by other means (declined a dialog): it ends without a tick and without red.</summary>
        public void Stopped()
        {
            cancelAsked = true;
        }

        /// <summary>The whole job, 0..1.</summary>
        public float Value
        {
            get
            {
                lock (sync)
                {
                    double inside = part >= 0 ? part : 0.92 * (1 - Math.Exp(-(DateTime.UtcNow - since).TotalMilliseconds / expectMs));
                    return (float)Math.Min(1, (stage + inside) / stages);
                }
            }
        }

        /// <summary>
        /// The footer's stop button (UI thread): the job ends itself as soon as it can. A job that asks first
        /// (an install half done) may hear "no": then nothing changes.
        /// </summary>
        internal void AskCancel()
        {
            Func<bool> a;
            lock (sync)
            {
                if (cancel == null || cancelAsked || asking || Ended) return;
                asking = true;
                a = cancel;
            }
            // A job that ends at once inside a() marks itself Stopped() first; one that asks first is "stopping"
            // only after the person said yes (it may finish normally while the question is open).
            bool stopping = false;
            try { stopping = a(); }
            finally
            {
                lock (sync)
                {
                    asking = false;
                    if (stopping)
                    {
                        cancelAsked = true;
                        if (!Ended) text = L.T("Прерываю…", "Stopping…");
                    }
                }
            }
        }
    }
}
