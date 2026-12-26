using System.Drawing;
using System.Windows.Forms;

namespace Wisp
{
    /// <summary>A hand-painted control made of parts (tabs, segments, list rows), as screen readers see it. UI thread.</summary>
    interface IAccessParts
    {
        int PartCount { get; }
        string PartName(int i);
        /// <summary>Client coordinates; empty when scrolled out of sight.</summary>
        Rectangle PartRect(int i);
        AccessibleRole PartRole(int i);
        AccessibleStates PartState(int i);
        /// <summary>The default action: what a click on the part does.</summary>
        void PartDo(int i);
        /// <summary>The part the keyboard is on, or -1.</summary>
        int PartFocused { get; }
    }

    /// <summary>What a painted control says to screen readers: its role, name, state and parts.</summary>
    class SkinAccess : Control.ControlAccessibleObject
    {
        readonly SkinControl owner;

        public SkinAccess(SkinControl owner) : base(owner)
        {
            this.owner = owner;
        }

        IAccessParts Parts { get { return owner as IAccessParts; } }

        public override AccessibleRole Role { get { return owner.AccessRole; } }

        public override string Name
        {
            get { return owner.AccessibleName ?? owner.AccessName; }
            set { base.Name = value; }
        }

        public override AccessibleStates State
        {
            get
            {
                var s = owner.AccessState;
                if (!owner.Enabled) s |= AccessibleStates.Unavailable;
                if (!owner.Visible) s |= AccessibleStates.Invisible;
                if (owner.CanSelect) s |= AccessibleStates.Focusable;
                if (owner.Focused) s |= AccessibleStates.Focused;
                return s;
            }
        }

        public override string DefaultAction { get { return Parts == null && owner.CanSelect ? L.T("Нажать", "Press") : null; } }

        public override void DoDefaultAction()
        {
            if (Parts == null && owner.Enabled) owner.Press();
        }

        public override int GetChildCount() { return Parts != null ? Parts.PartCount : 0; }

        public override AccessibleObject GetChild(int index)
        {
            var p = Parts;
            return p != null && index >= 0 && index < p.PartCount ? new PartAccess(this, owner, p, index) : null;
        }

        public override AccessibleObject GetFocused()
        {
            var p = Parts;
            if (!owner.Focused) return null;
            return p != null && p.PartFocused >= 0 ? GetChild(p.PartFocused) : this;
        }

        public override AccessibleObject HitTest(int x, int y)
        {
            var p = Parts;
            var at = owner.PointToClient(new Point(x, y));
            if (p != null)
                for (int i = 0; i < p.PartCount; i++)
                    if (p.PartRect(i).Contains(at)) return GetChild(i);
            return owner.ClientRectangle.Contains(at) ? this : null;
        }
    }

    class PartAccess : AccessibleObject
    {
        readonly SkinAccess parent;
        readonly SkinControl owner;
        readonly IAccessParts parts;
        readonly int index;

        public PartAccess(SkinAccess parent, SkinControl owner, IAccessParts parts, int index)
        {
            this.parent = parent;
            this.owner = owner;
            this.parts = parts;
            this.index = index;
        }

        bool Alive { get { return !owner.IsDisposed && index < parts.PartCount; } }

        public override AccessibleObject Parent { get { return parent; } }
        public override string Name { get { return Alive ? parts.PartName(index) : ""; } set { } }
        public override AccessibleRole Role { get { return Alive ? parts.PartRole(index) : AccessibleRole.None; } }

        public override Rectangle Bounds
        {
            get
            {
                var r = Alive ? parts.PartRect(index) : Rectangle.Empty;
                return r.IsEmpty ? r : owner.RectangleToScreen(r);
            }
        }

        public override AccessibleStates State
        {
            get
            {
                if (!Alive) return AccessibleStates.Invisible;
                var s = parts.PartState(index) | AccessibleStates.Focusable;
                if (!owner.Enabled) s |= AccessibleStates.Unavailable;
                if (parts.PartRect(index).IsEmpty) s |= AccessibleStates.Offscreen;
                if (owner.Focused && parts.PartFocused == index) s |= AccessibleStates.Focused;
                return s;
            }
        }

        public override string DefaultAction { get { return L.T("Нажать", "Press"); } }

        public override void DoDefaultAction()
        {
            if (Alive && owner.Enabled) parts.PartDo(index);
        }

        public override AccessibleObject Navigate(AccessibleNavigation dir)
        {
            if (dir == AccessibleNavigation.Next || dir == AccessibleNavigation.Down) return parent.GetChild(index + 1);
            if (dir == AccessibleNavigation.Previous || dir == AccessibleNavigation.Up) return parent.GetChild(index - 1);
            return null;
        }
    }
}
