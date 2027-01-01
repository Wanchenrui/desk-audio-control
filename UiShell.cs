using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

// A horizontal strip of real, focusable page tabs. Ctrl+1..4 and the arrow
// keys keep working when the form opens on a different page.
internal sealed class NavRail : UiControl
{
    sealed class Tab : ActionControl
    {
        public bool Active,Badge;
        public Tab() { AccessibleRole=AccessibleRole.PageTab; }
        sealed class TabPeer : Peer
        {
            public TabPeer(Tab tab) : base(tab) {}
            public override AccessibleStates State { get { return base.State | (((Tab)Owner).Active ? AccessibleStates.Selected : 0); } }
        }
        protected override AccessibleObject CreateAccessibilityInstance() { return new TabPeer(this); }
        protected override bool IsInputKey(Keys key)
        {
            return key==Keys.Left || key==Keys.Right || key==Keys.Up || key==Keys.Down || base.IsInputKey(key);
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (((NavRail)Parent).Advance(e.KeyData,true)) e.Handled=true;
            else base.OnKeyDown(e);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            float k=Theme.K(this);
            var g=e.Graphics;
            Font font=Theme.Face(this,10.5f,Active ? FontStyle.Bold : FontStyle.Regular);
            var box=ClientRectangle; box.Height-=Theme.Px(this,2);
            if (Hot && !Active) Theme.Fill(g,new RectangleF(4*k,7*k,Width-8*k,Height-14*k),4*k,Theme.SurfaceHi);
            Theme.Draw(g,Text,font,box,Active || Hot ? Theme.Ink : Theme.Muted,TextFormatFlags.HorizontalCenter);
            int width=Theme.Measure(Text,font);
            if (Active) using(var bar=new SolidBrush(Theme.Accent))
                g.FillRectangle(bar,(Width-width)/2,Height-Theme.Px(this,3),width,Theme.Px(this,3));
            if (Badge) using(var dot=new SolidBrush(Theme.Accent)) {
                Theme.Quality(g); g.FillEllipse(dot,(Width+width)/2+4*k,Height/2-9*k,5*k,5*k);
            }
            if (Ringed) Theme.Ring(g,new RectangleF(5*k,5*k,Width-10*k,Height-10*k),3*k,k);
        }
    }
    readonly List<Tab> entries=new List<Tab>();
    int index;
    public event EventHandler IndexChanged;
    public NavRail()
    {
        AccessibleRole=AccessibleRole.PageTabList;
        AccessibleName="页面"; TabStop=false;
        Text="桌面音频页面";
    }
    public void Add(string text)
    {
        int at=entries.Count;
        var tab=new Tab { Text=text,AccessibleName=text,AccessibleDescription="Ctrl + "+(at+1),Active=at==0,TabStop=at==0 };
        tab.Click+=delegate { Index=at; };
        entries.Add(tab); Controls.Add(tab); Arrange();
    }
    public int Index
    {
        get { return index; }
        set {
            if (index==value || value<0 || value>=entries.Count) return;
            index=value;
            for(int i=0;i<entries.Count;i++) {
                var tab=entries[i];
                tab.TabStop=tab.Active=i==value; tab.Invalidate();
            }
            var change=IndexChanged; if (change!=null) change(this,EventArgs.Empty);
        }
    }
    bool Advance(Keys key,bool moveFocus)
    {
        if (key==Keys.Left || key==Keys.Up) Index=index-1;
        else if (key==Keys.Right || key==Keys.Down) Index=index+1;
        else return false;
        if (moveFocus) entries[index].Focus();
        return true;
    }
    protected override bool IsInputKey(Keys key)
    {
        return key==Keys.Left || key==Keys.Right || key==Keys.Up || key==Keys.Down || base.IsInputKey(key);
    }
    protected override void OnKeyDown(KeyEventArgs e) { if (Advance(e.KeyData,false)) e.Handled=true; base.OnKeyDown(e); }
    public void Badge(int i,bool visible)
    {
        if (i>=0 && i<entries.Count && entries[i].Badge!=visible) {
            entries[i].Badge=visible; entries[i].Invalidate();
        }
    }
    void Arrange()
    {
        int x=Theme.Px(this,8);
        foreach(var tab in entries) {
            int width=Math.Max(Theme.Px(this,72),Theme.Measure(tab.Text,Theme.Face(this,10.5f,FontStyle.Bold))+Theme.Px(this,36));
            tab.SetBounds(x,0,width,Height); x+=width;
        }
    }
    protected override void OnResize(EventArgs e) { base.OnResize(e); Arrange(); }
}
