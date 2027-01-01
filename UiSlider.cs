using System;
using System.Drawing;
using System.Windows.Forms;

// Volume slider. Dragging is true while the pointer holds the thumb; Set updates the value silently.
internal sealed class FlatSlider : UiControl
{
    int val;
    bool drag;
    public int Minimum = 0, Maximum = 100;
    public bool FromCenter, Fader;
    public event EventHandler DragEnded;
    public event EventHandler ValueChanged;
    public bool Dragging { get { return drag; } }
    public int Value { get { return val; } }
    public FlatSlider() { Cursor = Cursors.Hand; AccessibleRole = AccessibleRole.Slider; }
    public void Set(int v) { Change(v, false); }

    void Change(int v, bool raise)
    {
        v = Math.Max(Minimum, Math.Min(Maximum, v));
        if (v == val) return;
        val = v; Invalidate();
        if (!raise) return;
        AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
        EventHandler h = ValueChanged; if (h != null) h(this, EventArgs.Empty);
    }
    int FromX(int x)
    {
        float k = Theme.K(this), pad = 10f * k, span = Math.Max(1f, Width - 2f * pad);
        return Minimum + (int)Math.Round((Maximum - Minimum) * Math.Max(0f, Math.Min(1f, (x - pad) / span)));
    }

    sealed class Peer : Control.ControlAccessibleObject
    {
        public Peer(FlatSlider owner) : base(owner) { }
        public override string Value { get { return ((FlatSlider)Owner).val + " %"; } }
    }
    protected override AccessibleObject CreateAccessibilityInstance() { return new Peer(this); }
    protected override bool IsInputKey(Keys key)
    {
        switch (key) {
            case Keys.Left: case Keys.Right: case Keys.Up: case Keys.Down:
            case Keys.Home: case Keys.End: case Keys.PageUp: case Keys.PageDown: return true;
        }
        return base.IsInputKey(key);
    }
    protected override void OnEnabledChanged(EventArgs e) { Cursor = Enabled ? Cursors.Hand : Cursors.Default; base.OnEnabledChanged(e); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        Focus(); drag = true; Capture=true; Change(FromX(e.X), true); Invalidate();
    }
    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (drag) Change(FromX(e.X), true); }
    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        if (drag && !Capture) EndDrag(true);
        base.OnMouseCaptureChanged(e);
    }
    void EndDrag(bool commit)
    {
        if (!drag) return;
        drag=false; Capture=false; Invalidate();
        var ended=DragEnded; if (commit && ended!=null) ended(this,EventArgs.Empty);
    }
    public void CancelDrag() { EndDrag(false); }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (drag && e.Button==MouseButtons.Left) { Change(FromX(e.X),true); EndDrag(true); }
        base.OnMouseUp(e);
    }
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (!Focused) { base.OnMouseWheel(e); return; }
        Change(val + Math.Sign(e.Delta) * 2, true);
        var handled = e as HandledMouseEventArgs; if (handled != null) handled.Handled = true;
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        int step = 0;
        switch (e.KeyCode) {
            case Keys.Left: case Keys.Down: step = -2; break;
            case Keys.Right: case Keys.Up: step = 2; break;
            case Keys.PageDown: step = -10; break;
            case Keys.PageUp: step = 10; break;
            case Keys.Home: Change(Minimum, true); e.Handled = true; break;
            case Keys.End: Change(Maximum, true); e.Handled = true; break;
        }
        if (step != 0) { Change(val + step, true); e.Handled = true; }
        base.OnKeyDown(e);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; Theme.Quality(g); float k = Theme.K(this);
        float pad = 10f * k, cy = Height / 2f, th = 4f * k, span = Width - 2f * pad;
        if (span<1f) return;
        float frac = Maximum == Minimum ? 0f : (val - Minimum) / (float)(Maximum - Minimum);
        Color tint=Enabled ? (Fader ? Theme.Signal : Theme.Accent) : (Fader ? Theme.Slot : Theme.Track);
        float x=pad+span*frac;
        if (Fader) {
            // The marks show position, not instantaneous signal level.
            cy-=2*k;
            using (var minor=new Pen(Theme.Slot,1))
            using (var major=new Pen(Theme.DeckLabel,1)) {
                g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.None;
                for (int i=0;i<=40;i++) {
                    float dx=(float)Math.Round(pad+span*i/40);
                    bool longTick=i%10==0;
                    g.DrawLine(longTick ? major : minor,dx,cy+8*k,dx,cy+(longTick ? 14 : 11)*k);
                }
                Theme.Quality(g);
            }
        }
        Theme.Fill(g,new RectangleF(pad,cy-th/2,span,th),1.5f*k,Fader ? Theme.Slot : Theme.Track);
        float from=FromCenter ? .5f : 0f,lo=Math.Min(from,frac),hi=Math.Max(from,frac);
        if (hi>lo) Theme.Fill(g,new RectangleF(pad+span*lo,cy-th/2,span*(hi-lo),th),1.5f*k,tint);
        float w=(Fader ? (drag ? 18 : 15) : 10)*k,h=(Fader ? (Hot || drag ? 24 : 22) : 17)*k;
        var grip=new RectangleF(x-w/2,cy-h/2,w,h);
        if (Fader && Enabled) {
            Theme.Outline(g,grip,2*k,Theme.Deck,2*k);
            Theme.Fill(g,grip,2*k,Hot || drag ? Color.White : Theme.DeckInk);
            using (var tick=new Pen(Theme.Deck,1.65f*k))
                g.DrawLine(tick,x,cy-h/2+3*k,x,cy+h/2-3*k);
        } else Theme.Fill(g,grip,2*k,tint);
        if (Ringed) Theme.Ring(g,ClientRectangle,3*k,k);
    }
}

// A quiet input produces a quiet meter. No synthetic animation.
internal sealed class LevelMeter : UiControl
{
    float level,hold;
    public LevelMeter() { SetStyle(ControlStyles.Selectable,false); TabStop=false; }
    public void Reset() { level=hold=0; Invalidate(); }
    public void Feed(float sample)
    {
        float v=Math.Max(0,Math.Min(1,sample));
        float next=v>level ? v : level-(level-v)*.32f;
        if (next<.005f) next=0;
        float peak=v>=hold ? v : Math.Max(v,hold-.027f);
        bool changed=(int)(next*Width)!=(int)(level*Width) || (int)(peak*Width)!=(int)(hold*Width);
        level=next; hold=peak;
        if (changed) Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        float k=Theme.K(this);
        int n=Math.Max(1,(int)(Width/(4*k)));
        var g=e.Graphics;
        using(var off=new SolidBrush(Theme.DeckRule))
        using(var active=new SolidBrush(Theme.DeckLabel))
        using(var high=new SolidBrush(Theme.Signal)) {
            int peak=(int)(hold*(n-1));
            int h=(int)Math.Round(k*7);
            for(int i=0;i<n;i++) {
                int a=i*Width/n,b=(i+1)*Width/n;
                bool lit=i<level*n || (i==peak && hold>.01f);
                g.FillRectangle(!lit ? off : i>=n*.82f ? high : active,a,(Height-h)/2,Math.Max(1,b-a-(int)Math.Round(k)),h);
            }
        }
    }
}
