using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

// A live version of the same two lists, not a second device-selection
// policy. Only a click outside or Escape closes it, so volume remains at
// hand after a switch.
internal sealed class QuickPanel : DpiWindow
{
    static int closedAt=unchecked(Environment.TickCount-500);
    public static bool JustClosed { get { return unchecked((uint)(Environment.TickCount-closedAt))<350; } }

    readonly ToolTip hints=new ToolTip { InitialDelay=720 };
    readonly NavRail tabs=new NavRail();
    readonly PillButton full=new PillButton { Text="完整面板",Symbol=Mark.Right,Kind=ButtonLook.Link,AccessibleName="打开完整面板" };
    readonly DeviceList[] lists=new DeviceList[2];
    readonly Caption[] names=new Caption[2],readings=new Caption[2];
    readonly FlatSlider[] sliders=new FlatSlider[2];
    readonly PillButton[] mute=new PillButton[2];
    readonly Surface[] decks=new Surface[2];
    readonly string[] current=new string[2];
    readonly Caption feedback=new Caption { Role=Tone.Muted,Pt=9f,Wrap=true };
    readonly Timer timeout=new Timer { Interval=5000 };
    Rectangle workArea;
    int limit;
    bool done;
    public int Flow { get { return tabs.Index; } }
    int P(float v) { return Theme.Px(this,v); }

    public QuickPanel(List<EndpointView>[] ports,string[] defaults,string[] calls,
        Action<AudioItem> choose,Action<EndpointView> inspect,Action<int,int,bool> adjust,
        Action<int> flush,Action<int,bool> setMute,Action open)
    {
        FormBorderStyle=FormBorderStyle.None; ShowInTaskbar=false; TopMost=true; KeyPreview=true;
        StartPosition=FormStartPosition.Manual; AutoScaleMode=AutoScaleMode.None;
        DoubleBuffered=true; BackColor=Theme.Surface; Font=Theme.Face(this,9f); AccessibleName="音频快捷面板";
        workArea=Screen.FromPoint(Cursor.Position).WorkingArea;
        tabs.Add("输出"); tabs.Add("输入");
        Controls.Add(tabs);
        full.Click+=delegate { Dismiss(); open(); };
        Controls.Add(full);
        for(int i=0;i<2;i++) {
            int f=i;
            decks[f]=new Surface { Deck=true };
            Controls.Add(decks[f]);
            names[f]=new Caption { Pt=10.5f,Bold=true,FixedInk=Theme.DeckInk };
            readings[f]=new Caption { Pt=16f,Numeric=true,FixedInk=Theme.DeckInk,Align=ContentAlignment.MiddleRight };
            mute[f]=new PillButton { Kind=ButtonLook.Deck,Enabled=false,AccessibleName=f==0 ? "扬声器静音" : "麦克风静音" };
            mute[f].Click+=delegate { setMute(f,!mute[f].On); };
            sliders[f]=new FlatSlider { Fader=true,Enabled=false,AccessibleName=f==0 ? "输出音量" : "输入音量" };
            sliders[f].ValueChanged+=delegate {
                readings[f].Text=sliders[f].Value+"%";
                adjust(f,sliders[f].Value,sliders[f].Dragging);
            };
            sliders[f].DragEnded+=delegate { flush(f); };
            decks[f].Controls.AddRange(new Control[]{names[f],readings[f],mute[f],sliders[f]});
            lists[f]=new DeviceList(f,hints);
            lists[f].Chosen+=row=>choose(row.Port);
            lists[f].Inspected+=row=>{ Dismiss(); inspect(row); };
            Controls.Add(lists[f]);
        }
        Controls.Add(feedback);
        timeout.Tick+=delegate { timeout.Stop(); ClearNote(); };
        tabs.IndexChanged+=delegate { ShowDirection(); ClearNote(); };
        LayoutFlyout();
        Bind(ports,defaults,calls);
        if (ports[0].Count==0 && ports[1].Count>0) tabs.Index=1;
        ShowDirection(); ClearNote();
    }

    // DeviceList and NavRail lay out their own children on resize. Calling
    // Control.Scale on their descendants as well would scale hit areas twice
    // when the tray is on a different monitor than the initial window handle.
    protected override void ScaleWindow(float ratio,Rectangle rect)
    {
        if (lists[1]==null) return;
        workArea=Screen.FromRectangle(rect).WorkingArea;
        Font=Theme.Face(this,9f);
        LayoutFlyout();
        Arrange();
        Position();
        lists[Flow].RevealCurrent();
    }
    void LayoutFlyout()
    {
        int width=Math.Min(P(412),workArea.Width-P(12));
        int line=P(37);
        limit=Math.Max(1,Math.Min(12,(workArea.Height-P(236))/line));
        Width=width;
        tabs.SetBounds(1,tabs.Top,width-P(130),P(42));
        full.SetBounds(width-P(116),full.Top,P(106),P(32));
        for (int f=0;f<2;f++) {
            decks[f].SetBounds(1,decks[f].Top,width-2,P(105));
            names[f].SetBounds(P(17),P(8),width-P(104),P(32));
            readings[f].SetBounds(width-P(92),P(8),P(72),P(32));
            mute[f].SetBounds(P(16),P(51),P(90),P(30));
            sliders[f].SetBounds(P(114),P(48),width-P(129),P(40));
            lists[f].RowHeight=line;
            SizeList(f,lists[f].Count);
        }
        feedback.SetBounds(P(18),1,width-P(36),P(37));
    }
    void SizeList(int flow,int count)
    {
        var list=lists[flow];
        int height=Math.Max(1,Math.Min(limit,count))*list.RowHeight;
        list.SetBounds(P(8),list.Top,Width-P(16),height);
    }

    void ClearNote()
    {
        feedback.Text=(Flow==0 ? "切换输出" : "切换输入")+"    "+lists[Flow].Count+" 项";
        feedback.Role=Tone.Muted;
        hints.SetToolTip(feedback,null); Arrange();
    }
    public void Note(string message,Tone tone)
    {
        feedback.Text=message; feedback.Role=tone;
        hints.SetToolTip(feedback,message);
        timeout.Stop(); timeout.Start(); Arrange();
    }
    public void Pending(int flow,string id) { lists[flow].Pending=id; }
    public void Bind(List<EndpointView>[] ports,string[] defaults,string[] calls)
    {
        int oldCount=lists[Flow].Count;
        for(int i=0;i<2;i++) {
            var selected=ports[i].FirstOrDefault(v=>String.Equals(v.Port.Id,defaults[i],StringComparison.OrdinalIgnoreCase));
            string id=selected==null ? null : selected.Port.Id;
            if (id==null || !String.Equals(current[i],id,StringComparison.OrdinalIgnoreCase)) {
                current[i]=id;
                sliders[i].CancelDrag(); Sync(i,-1,null);
            }
            names[i].Text=selected==null ? "未指定默认设备" : selected.Title;
            SizeList(i,ports[i].Count);
            lists[i].Bind(ports[i],defaults[i],calls[i],true);
        }
        Arrange();
        if (oldCount!=lists[Flow].Count && !timeout.Enabled) ClearNote();
    }
    void Arrange()
    {
        // The controls nearest the tray remain under the pointer even if
        // the active list changes height when moving from output to input.
        int hNote=Math.Max(P(37),Math.Min(P(54),Theme.MeasureWrapped(feedback.Text,Theme.Face(this,feedback.Pt),feedback.Width)+P(7)));
        feedback.Height=hNote;
        foreach(var list in lists) list.Top=feedback.Bottom+P(3);
        int y=lists[Flow].Bottom+P(8);
        foreach (var deck in decks) deck.Top=y;
        tabs.Top=y+decks[0].Height;
        full.Top=tabs.Top+(tabs.Height-full.Height)/2;
        int h=tabs.Bottom+1;
        if (h!=Height) { Height=h; if (Visible) Position(); }
    }
    public void HoldMute(int flow) { mute[flow].Enabled=false; }
    public void Sync(int f,int level,bool? muted,bool writingMute=false)
    {
        sliders[f].Enabled=level>=0;
        if (!sliders[f].Dragging) {
            sliders[f].Set(Math.Max(0,level));
            readings[f].Text=level<0 ? "—" : level+"%";
        }
        mute[f].Enabled=muted.HasValue && !writingMute;
        mute[f].On=muted==true;
        mute[f].Text=muted==true ? "取消静音" : "静音";
        mute[f].Symbol=f==0 ? (muted==true ? Mark.MuteSpeaker : Mark.Speaker) : (muted==true ? Mark.MuteMic : Mark.Mic);
        mute[f].AccessibleName=(f==0 ? "输出" : "输入")+mute[f].Text;
    }
    void ShowDirection()
    {
        for(int i=0;i<2;i++) decks[i].Visible=lists[i].Visible=Flow==i;
        Arrange();
        if (Visible) lists[Flow].RevealCurrent();
    }
    void Dismiss() { if (!done) { done=true; Close(); } }
    void Position()
    {
        Location=new Point(Math.Max(workArea.Left,workArea.Right-Width-P(12)),Math.Max(workArea.Top,workArea.Bottom-Height-P(12)));
    }
    public void Display()
    {
        Position(); Show(); Activate(); lists[Flow].RevealCurrent();
    }
    protected override CreateParams CreateParams { get { var cp=base.CreateParams; cp.ExStyle|=0x80; return cp; } }
    protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); Dismiss(); }
    protected override bool ProcessCmdKey(ref Message msg,Keys key)
    {
        if (key==Keys.Escape) { Dismiss(); return true; }
        if (key==(Keys.Control|Keys.D1) || key==(Keys.Control|Keys.D2)) {
            tabs.Index=key==(Keys.Control|Keys.D1) ? 0 : 1; return true;
        }
        return base.ProcessCmdKey(ref msg,key);
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) { hints.Dispose(); timeout.Dispose(); }
        base.Dispose(disposing);
    }
    protected override void OnFormClosed(FormClosedEventArgs e) { closedAt=Environment.TickCount; base.OnFormClosed(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using(var p=new Pen(Theme.Border)) {
            e.Graphics.DrawRectangle(p,0,0,Width-1,Height-1);
            e.Graphics.DrawLine(p,P(14),feedback.Bottom,Width-P(14),feedback.Bottom);
        }
    }
}
