using System;
using System.Drawing;
using System.Windows.Forms;

internal enum ButtonLook { Soft, Solid, Ghost, Link, Deck, Menu }

// Activation always belongs to the control that received the press.
// Right-click is reserved for endpoint details, never a route change.
internal class ActionControl : UiControl
{
    bool pointer;
    Keys armed;
    public ActionControl()
    {
        SetStyle(ControlStyles.StandardClick | ControlStyles.StandardDoubleClick,false);
        Cursor=Cursors.Hand;
        AccessibleRole=AccessibleRole.PushButton;
    }
    protected override bool IsInputKey(Keys key)
    {
        return key==Keys.Enter || key==Keys.Space || base.IsInputKey(key);
    }
    protected override void OnEnabledChanged(EventArgs e)
    {
        if (!Enabled) CancelPress();
        Cursor=Enabled ? Cursors.Hand : Cursors.Default;
        base.OnEnabledChanged(e);
    }
    public void CancelPress()
    {
        bool update=Pressed;
        Pressed=pointer=false; armed=Keys.None;
        if (IsHandleCreated && Capture) Capture=false;
        if (update) Invalidate();
    }
    public void PerformClick() { if (Enabled && !IsDisposed) OnClick(EventArgs.Empty); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button!=MouseButtons.Left || !Enabled) return;
        Focus(); Capture=true;
        Pressed=pointer=true; Invalidate();
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        bool activate=pointer && e.Button==MouseButtons.Left && ClientRectangle.Contains(e.Location);
        CancelPress(); base.OnMouseUp(e);
        if (activate) PerformClick();
    }
    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        if (!Capture && pointer) CancelPress();
        base.OnMouseCaptureChanged(e);
    }
    protected override void OnLostFocus(EventArgs e) { CancelPress(); base.OnLostFocus(e); }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyData==Keys.Space || e.KeyData==Keys.Enter) {
            armed=e.KeyData; Pressed=true; Invalidate(); e.Handled=true;
        }
        base.OnKeyDown(e);
    }
    protected override void OnKeyUp(KeyEventArgs e)
    {
        if (armed==e.KeyCode && Pressed) {
            CancelPress(); e.Handled=true; PerformClick();
        }
        base.OnKeyUp(e);
    }
    protected class Peer : Control.ControlAccessibleObject
    {
        public Peer(ActionControl owner) : base(owner) {}
        public override string DefaultAction { get { return "按下"; } }
        public override void DoDefaultAction()
        {
            if (Owner.IsHandleCreated && !Owner.IsDisposed) Owner.BeginInvoke((Action)((ActionControl)Owner).PerformClick);
        }
    }
    protected override AccessibleObject CreateAccessibilityInstance() { return new Peer(this); }
}

internal sealed class PillButton : ActionControl
{
    ButtonLook look;
    public ButtonLook Kind { get { return look; } set { if (look!=value) { look=value; Invalidate(); } } }
    public Mark Symbol;
    bool on;
    public bool On { get { return on; } set { if (on!=value) { CancelPress(); on=value; Invalidate(); } } }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics; Theme.Quality(g); float k=Theme.K(this);
        float t=Enabled ? Pressed ? .17f : Hot ? .085f : 0f : 0f;
        Color fill=Color.Empty,ink=Theme.Ink,line=Color.Empty;
        bool menu=Kind==ButtonLook.Menu;
        if (Kind==ButtonLook.Deck) {
            ink=on ? Theme.Deck : Theme.DeckInk;
            fill=on ? Theme.Signal : Theme.Mix(Theme.Deck,Theme.DeckInk,.055f+t);
            line=on ? Theme.Signal : Theme.Mix(Theme.Deck,Theme.DeckInk,.28f+t);
        } else if (on) { fill=Theme.AccentSoft; ink=Theme.Accent; line=Theme.Accent; }
        else if (Kind==ButtonLook.Solid) { fill=Theme.Mix(Theme.Accent,Theme.Ink,t); ink=Theme.OnAccent; }
        else if (Kind==ButtonLook.Soft) fill=Theme.Mix(Theme.SurfaceHi,Theme.Ink,t);
        else if (Kind==ButtonLook.Link) {
            if (t>0) fill=Theme.Mix(Theme.Window,Theme.Ink,t);
            ink=t>0 ? Theme.Ink : Theme.Muted;
        } else {
            line=Hot && Enabled ? Theme.Muted : Theme.Border;
            if (menu || t>0) fill=Theme.Mix(Theme.Surface,Theme.Ink,t*.6f);
        }
        if (!Enabled) {
            Color background=Kind==ButtonLook.Deck ? Theme.Deck : Theme.Surface;
            ink=Theme.Mix(Theme.Muted,background,.20f);
            if (!fill.IsEmpty) fill=Theme.Mix(fill,background,.6f);
        }
        var r=new RectangleF(.5f,.5f,Width-1,Height-1);
        float rad=3.5f*k;
        if (!fill.IsEmpty) Theme.Fill(g,r,rad,fill);
        if (!line.IsEmpty) Theme.Outline(g,r,rad,line,1);
        Font font=Theme.Face(this,9.5f,on || Kind==ButtonLook.Solid ? FontStyle.Bold : FontStyle.Regular);
        int pad=(int)(menu ? 12*k : 7*k);
        int symbol=Symbol==Mark.None ? 0 : (int)(16*k);
        int extra=symbol>0 && Text.Length>0 ? (int)(7*k) : 0;
        int x=menu ? pad : Math.Max(pad,(Width-Theme.Measure(Text,font)-symbol-extra)/2);
        if (symbol>0) {
            AudioMark.Draw(g,Symbol,new Rectangle(x,(Height-symbol)/2,symbol,symbol),ink);
            x+=symbol+extra;
        }
        if (menu) {
            int d=(int)(15*k);
            AudioMark.Draw(g,Mark.Down,new Rectangle(Width-d-pad,(Height-d)/2,d,d),Theme.Muted);
            pad+=d+(int)(6*k);
        }
        if (Text.Length>0) Theme.Draw(g,Text,font,new Rectangle(x,0,Width-x-pad+1,Height),ink,TextFormatFlags.Left);
        if (Ringed) Theme.Ring(g,ClientRectangle,rad,k);
    }
}
