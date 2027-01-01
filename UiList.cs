using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

internal sealed class DeviceList : Panel
{
    sealed class Entry
    {
        public readonly PortButton Pick=new PortButton();
        public readonly PillButton More=new PillButton { Kind=ButtonLook.Link,Symbol=Mark.More,TabStop=false };
    }
    readonly List<Entry> rows=new List<Entry>();
    readonly Dictionary<string,Entry> index=new Dictionary<string,Entry>(StringComparer.OrdinalIgnoreCase);
    readonly int flow;
    readonly ToolTip tips;
    string pending;
    bool loaded,arranging;
    int lineHeight=40;
    public event Action<EndpointView> Chosen,Inspected;
    public DeviceList(int direction,ToolTip hints)
    {
        flow=direction; tips=hints; AutoScroll=true; TabStop=false; BackColor=Theme.Surface;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw,true);
        AccessibleRole=AccessibleRole.List; AccessibleName=flow==0 ? "切换默认输出" : "切换默认输入";
    }
    int P(float v) { return Theme.Px(this,v); }
    public int Count { get { return rows.Count; } }
    public int RowHeight { get { return lineHeight; } set { if (value!=lineHeight) { lineHeight=value; Arrange(); } } }
    public string Pending
    {
        set {
            pending=value;
            foreach(var r in rows) r.Pick.Pending=Same(r.Pick.Row.Port.Id,value);
        }
    }
    static bool Same(string a,string b) { return String.Equals(a,b,StringComparison.OrdinalIgnoreCase); }
    public void Restyle() { BackColor=Theme.Surface; Theme.Native(this); Invalidate(true); }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Theme.Native(this); }

    Entry Create()
    {
        var row=new Entry();
        row.Pick.Click+=delegate { if (Chosen!=null) Chosen(row.Pick.Row); };
        row.Pick.Details+=delegate { if (Inspected!=null) Inspected(row.Pick.Row); };
        row.More.Click+=delegate { if (Inspected!=null) Inspected(row.Pick.Row); };
        row.Pick.GotFocus+=delegate { SetTabStop(row); };
        row.More.KeyDown+=(s,e)=>{
            if (e.KeyData==Keys.Left || e.KeyData==Keys.Escape) { row.Pick.Focus(); e.Handled=true; }
        };
        Controls.Add(row.Pick); Controls.Add(row.More);
        return row;
    }
    void SetTabStop(Entry focus)
    {
        foreach(var row in rows) { row.Pick.TabStop=row==focus; row.More.TabStop=row==focus; }
    }
    public void Bind(IList<EndpointView> devices,string actual,string calls,bool hasSnapshot)
    {
        bool layout=rows.Count!=devices.Count || !rows.Select(r=>r.Pick.Row.Port.Id).SequenceEqual(devices.Select(p=>p.Port.Id),StringComparer.OrdinalIgnoreCase);
        bool emptyChanged=loaded!=hasSnapshot;
        loaded=hasSnapshot;
        SuspendLayout();
        try {
            var ids=new HashSet<string>(devices.Select(p=>p.Port.Id),StringComparer.OrdinalIgnoreCase);
            foreach(var key in index.Keys.Where(id=>!ids.Contains(id)).ToArray()) {
                var obsolete=index[key];
                // WinForms tries to focus the next sibling on removal, even
                // if the inactive form is behind a foreground tray flyout.
                var owner=FindForm();
                if (owner!=null && !owner.ContainsFocus &&
                    (owner.ActiveControl==obsolete.Pick || owner.ActiveControl==obsolete.More))
                    owner.ActiveControl=null;
                tips.SetToolTip(obsolete.Pick,null); tips.SetToolTip(obsolete.More,null);
                obsolete.Pick.CancelPress(); obsolete.More.CancelPress();
                obsolete.Pick.Dispose(); obsolete.More.Dispose(); index.Remove(key);
            }
            rows.Clear();
            int number=0;
            foreach(var device in devices) {
                string id=device.Port.Id;
                Entry row;
                if (!index.TryGetValue(id,out row)) { row=Create(); index.Add(id,row); }
                if (row.Pick.Row!=null) {
                    if (row.Pick.Row.Title!=device.Title || row.Pick.Row.Port.Name!=device.Port.Name) layout=true;
                    if (!device.Available) row.Pick.CancelPress();
                }
                row.Pick.Bind(device,Same(id,actual),Same(id,calls));
                row.Pick.Pending=Same(id,pending);
                row.More.AccessibleName="调节 "+device.Title;
                row.More.AccessibleDescription="查看端口详情、音量与用途";
                string hint="调节 "+device.Title;
                if (tips.GetToolTip(row.More)!=hint) tips.SetToolTip(row.More,hint);
                row.Pick.TabIndex=number++; row.More.TabIndex=number++;
                rows.Add(row);
            }
            SetTabStop(rows.FirstOrDefault(r=>r.Pick.Focused || r.More.Focused) ??
                rows.FirstOrDefault(r=>r.Pick.Selected) ?? rows.FirstOrDefault());
        } finally { ResumeLayout(false); }
        if (layout) Arrange();
        if (layout || emptyChanged) Invalidate();
    }

    public void RevealCurrent()
    {
        var current=rows.FirstOrDefault(r=>r.Pick.Selected) ?? rows.FirstOrDefault();
        if (current!=null) ScrollControlIntoView(current.Pick);
    }
    public bool Navigate(PortButton button,Keys key)
    {
        int i=rows.FindIndex(r=>r.Pick==button);
        if (i<0) return false;
        int step=Math.Max(1,ClientSize.Height/Math.Max(1,lineHeight)-1);
        switch (key) {
            case Keys.Up: i--; break;
            case Keys.Down: i++; break;
            case Keys.PageDown: i+=step; break;
            case Keys.PageUp: i-=step; break;
            case Keys.Home: i=0; break;
            case Keys.End: i=rows.Count-1; break;
            case Keys.Right: rows[i].More.Focus(); return true;
            default: return false;
        }
        var target=rows[Math.Max(0,Math.Min(rows.Count-1,i))];
        target.Pick.Focus(); ScrollControlIntoView(target.Pick); return true;
    }

    void Arrange()
    {
        if (arranging || rows==null) return;
        arranging=true;
        SuspendLayout();
        try {
            int total=rows.Count*lineHeight;
            AutoScrollMinSize=new Size(0,total);
            int more=P(36);
            // The previous client size can still include the old scroll
            // bars in WM_SIZE. Derive a single vertical viewport, then
            // update all child bounds before recalculating scroll ranges.
            int reserve=total>Height ? SystemInformation.VerticalScrollBarWidth : 0;
            int width=Math.Max(0,Width-reserve-more-P(2)),y=AutoScrollPosition.Y;
            foreach (var item in rows) {
                if (item.Pick.Top!=y || item.Pick.Height!=lineHeight) item.Pick.CancelPress();
                if (item.More.Top!=y+1 || item.More.Left!=width+P(2)) item.More.CancelPress();
                item.Pick.SetBounds(0,y,width,lineHeight);
                item.More.SetBounds(width+P(2),y+1,more,lineHeight-2);
                string title=item.Pick.Row.Title;
                string tip=Theme.Measure(title,Theme.Face(this,10.5f,FontStyle.Bold))>width-P(124) ?
                    item.Pick.Row.Port.Name : null;
                if (tips.GetToolTip(item.Pick)!=(tip??"")) tips.SetToolTip(item.Pick,tip);
                y+=lineHeight;
            }
        } finally {
            ResumeLayout(true);
            AdjustFormScrollbars(true);
            arranging=false;
        }
    }
    protected override void OnResize(EventArgs e) { base.OnResize(e); Arrange(); }
    protected override void OnPaint(PaintEventArgs e)
    {
        if (rows.Count>0) return;
        string message=loaded ? (flow==0 ? "没有可用的输出设备" : "没有可用的输入设备") : "正在读取设备…";
        Theme.Draw(e.Graphics,message,Theme.Face(this,10f),new Rectangle(0,P(10),Width,P(36)),Theme.Muted,TextFormatFlags.HorizontalCenter);
    }
}
