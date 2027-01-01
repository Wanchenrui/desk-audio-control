using System;
using System.Drawing;
using System.Windows.Forms;

// The entire row chooses an endpoint. Its separate sibling button opens
// the controls for that very endpoint without changing a default.
internal sealed class PortButton : ActionControl
{
    public EndpointView Row { get; private set; }
    bool selected,calls,pending;
    public bool Selected { get { return selected; } }
    public bool Pending { get { return pending; } set { if (pending!=value) { pending=value; Invalidate(); } } }
    public event Action Details;
    public PortButton() { AccessibleRole=AccessibleRole.RadioButton; }

    public void Bind(EndpointView row,bool isDefault,bool isCall)
    {
        if (Row!=null && !String.Equals(Row.Port.Id,row.Port.Id,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Port buttons cannot be rebound to another endpoint.");
        bool redraw=Row==null || Row.Title!=row.Title || Row.Kind!=row.Kind ||
            Row.Available!=row.Available || Row.Form!=row.Form || Row.Headset!=row.Headset || selected!=isDefault || calls!=isCall;
        Row=row; selected=isDefault; calls=isCall;
        if (!redraw) return;
        Text=row.Title;
        AccessibleName=(row.Port.Flow==0 ? "输出 " : "输入 ")+row.Title+(selected ? "，当前默认" : "")+
            (calls ? "，通话默认" : "")+(row.Available ? "" : "，已断开");
        AccessibleDescription=row.Port.Name+"。按 Enter 切换，Shift + F10 打开详情。";
        Cursor=row.Available ? Cursors.Hand : Cursors.Default;
        Invalidate(); AccessibilityNotifyClients(AccessibleEvents.StateChange,-1);
    }

    sealed class RadioPeer : Peer
    {
        public RadioPeer(PortButton row) : base(row) {}
        public override string DefaultAction { get { return "切换设备"; } }
        public override AccessibleStates State
        {
            get {
                var owner=(PortButton)Owner;
                return base.State | (owner.Selected ? AccessibleStates.Checked : 0) |
                    (owner.Row!=null && !owner.Row.Available ? AccessibleStates.Unavailable : 0);
            }
        }
    }
    protected override AccessibleObject CreateAccessibilityInstance() { return new RadioPeer(this); }
    protected override bool IsInputKey(Keys key)
    {
        return key==Keys.Up || key==Keys.Down || key==Keys.Home || key==Keys.End ||
            key==Keys.PageUp || key==Keys.PageDown || key==Keys.Right || base.IsInputKey(key);
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        var list=Parent as DeviceList;
        if (e.KeyData==Keys.Apps || e.KeyData==(Keys.Shift|Keys.F10)) {
            if (Details!=null) Details();
            e.SuppressKeyPress=true;
        } else if (list!=null && list.Navigate(this,e.KeyData)) e.SuppressKeyPress=true;
        else base.OnKeyDown(e);
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button==MouseButtons.Right && Details!=null && ClientRectangle.Contains(e.Location)) Details();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (Row==null) return;
        var g=e.Graphics; Theme.Quality(g);
        float k=Theme.K(this);
        int pad=Theme.Px(this,10),d=Theme.Px(this,19);
        Color ink=!Row.Available ? Theme.Muted : selected ? Theme.Accent : Theme.Ink;
        if (Hot || Pressed || selected || pending) {
            Color fill=selected ? Theme.AccentSoft : Theme.SurfaceHi;
            if (Hot || Pressed) fill=Theme.Mix(fill,Theme.Ink,Pressed ? .08f : .028f);
            Theme.Fill(g,new RectangleF(0,1,Width,Height-2),4*k,fill);
        }
        AudioMark.Draw(g,AudioMark.Device(Row),new Rectangle(pad,(Height-d)/2,d,d),selected ? ink : Theme.Muted);
        int left=pad+d+Theme.Px(this,12);
        int right=Width-pad;
        string state=pending ? "切换中" : !Row.Available ? "已断开" : selected ? "默认" : calls ? "通话" : "";
        if (state!="") {
            var font=Theme.Face(this,9f,selected ? FontStyle.Bold : FontStyle.Regular);
            int sw=Theme.Measure(state,font);
            Theme.Draw(g,state,font,new Rectangle(right-sw-2,0,sw+2,Height),selected || pending ? Theme.Accent : Theme.Muted,TextFormatFlags.Right);
            right-=sw+Theme.Px(this,6);
            if (selected && !pending && Row.Available) {
                int dd=Theme.Px(this,15);
                AudioMark.Draw(g,Mark.Check,new Rectangle(right-dd,(Height-dd)/2,dd,dd),Theme.Accent);
                right-=dd;
            }
        } else {
            Theme.Draw(g,Row.Kind,Theme.Face(this,9f),new Rectangle(right-Theme.Px(this,68),0,Theme.Px(this,68),Height),Theme.Muted,TextFormatFlags.Right);
            right-=Theme.Measure(Row.Kind,Theme.Face(this,9f));
        }
        Theme.Draw(g,Row.Title,Theme.Face(this,10.5f,selected ? FontStyle.Bold : FontStyle.Regular),
            new Rectangle(left,0,right-left-Theme.Px(this,10),Height),ink,TextFormatFlags.Left);
        if (Ringed) Theme.Ring(g,ClientRectangle,4*k,k);
    }
}
