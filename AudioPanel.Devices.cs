using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

internal sealed partial class AudioPanel
{
    readonly ToolTip hints=new ToolTip { AutoPopDelay=8500,InitialDelay=780,ReshowDelay=260,ShowAlways=false };
    Caption status,summaryTitle,summaryReason,commTitle;
    PillButton summaryAction,detailsButton,historyButton,refreshButton,mixerButton,findButton;
    Surface summary,communication;
    SceneSignals observed;
    long updateSummaryAt;
    string lastDecision;
    readonly DeviceList[] lists=new DeviceList[2];
    readonly List<EndpointView>[] ports={new List<EndpointView>(),new List<EndpointView>()};
    readonly Surface[] lane=new Surface[2];
    readonly Caption[] activeName=new Caption[2],laneName=new Caption[2],laneValue=new Caption[2],unit=new Caption[2],
        listTitle=new Caption[2],listCount=new Caption[2],callLabel=new Caption[2];
    readonly PillButton[] calls=new PillButton[2],mute=new PillButton[2];
    readonly FlatSlider[] volume=new FlatSlider[2];
    readonly VolumeWriter[] writers=new VolumeWriter[2];
    readonly LevelMeter[] meter=new LevelMeter[2];
    readonly MeterSampler peakReader;
    readonly AudioItem[] chosen=new AudioItem[2];
    readonly bool[] mutedState=new bool[2];
    bool refreshing;

    void Describe(Control item,string text)
    {
        item.AccessibleDescription=text;
        if (hints.GetToolTip(item)!=(text??"")) hints.SetToolTip(item,text);
    }
    string GuardSummary(SwitchGuard guard)
    {
        switch (guard.Code) {
            case "virtual_monitor": return virtualOffers && preferNew ? "虚拟线路在用，切换前会询问。" : "虚拟线路在用，仍可手动切换。";
            case "capture": return "正在录音，仍可手动切换。";
            case "shared_playback": return "有应用在播放，切换前会询问。";
            case "camera": return "摄像头正在使用，仍可手动切换。";
            case "call": return "通话中，保留当前设备。";
            case "away": return "离开期间保留当前设备。";
            case "usage_unknown": return "暂时无法确认设备占用，仍可手动切换。";
        }
        return guard.Reason;
    }
    void UpdateSummary()
    {
        if (summary==null || offerButton==null) return;
        var guard=observed==null ? null : SwitchGuard.Evaluate(observed);
        bool offer=offerButton.Enabled && pendingRoute!=null && clock.ElapsedMilliseconds<offerUntil;
        bool paused=guard!=null && (guard.Blocked || (guard.Code=="virtual_monitor" && !virtualOffers));
        string scene=scenes.Current ?? "识别中";
        int wait=(int)Math.Ceiling((quietUntil-clock.ElapsedMilliseconds)/1000.0);
        string title=!preferNew ? "手动切换" : offer ? "建议切换输出" :
            guard==null ? "自动切换" : wait>0 ? "保留当前设备" : paused ? "自动切换已暂停" :
            autonomy==0 ? "仅提醒" : guard.MaxLevel==1 || autonomy==1 ? "切换前询问" : "自动切换";
        string detail=!preferNew ? "设备接入时，由你选择是否切换。" :
            offer ? pendingRoute.Evidence.Winner().Name :
            guard==null ? "正在检查设备…" :
            wait>0 ? "还剩 "+wait+" 秒恢复自动判断。" :
            !paused && autonomy==0 ? "有合适的输出时仅提醒，不会自动切换。" :
            !paused && autonomy==1 ? "有合适的输出时，等你确认再切换。" :
            GuardSummary(guard) ?? "接入设备或场景变化时，重新选择输出。";
        summaryTitle.Text=title;
        summaryReason.Text=detail;
        Describe(summaryTitle,detail);
        bool layout=summaryAction.Visible!=offer && summary.Visible;
        summaryAction.Visible=offer;
        if (built && layout) LayoutDevices(pages[0]);
        summaryAction.Text=offer ? "切到这台" : "";
        detailsButton.Text=offer ? "查看原因" : "详情";
        summaryAction.AccessibleName=offer ? "接受建议，切到 "+detail : "";
        sceneStatus.Text=scene=="离开" ? title : title+"    "+scene;
        sceneStatus.Role=Tone.Ink;
        if (policyNote!=null) {
            policyNote.Text=detail;
            policyNote.Role=Tone.Muted;
            Describe(policyNote,detail);
        }
    }
    void ShowBasis()
    {
        var signals=observed;
        if (signals==null) { Notify("正在读取音频设备…"); return; }
        var guard=SwitchGuard.Evaluate(signals);
        string info=summaryTitle.Text+"\r\n"+(!preferNew ? "已关闭自动切换" : guard.Reason ?? "没有检测到会阻止切换的占用")+
            (signals.CaptureLabel==null || (guard.Code!="virtual_monitor" && guard.Code!="capture") ? "" : "\r\n正在使用  "+signals.CaptureLabel)+
            "\r\n播放会话  "+signals.Sessions+"    当前策略  "+(preferNew ? autonomyLabels[autonomy+1] : "手动")+
            "\r\n\r\n默认输出  "+NameFor(defaultOut,0)+"\r\n默认输入  "+NameFor(defaultIn,1)+
            (lastDecision==null ? "" : "\r\n\r\n最近一次判断\r\n"+lastDecision)+
            "\r\n\r\n手动选择保持 30 秒后才计入偏好。短暂试听不会提高自动切换的优先级。";
        if (guard.Code=="virtual_monitor") info+="\r\n这条虚拟输入由 Windows 音频服务使用。可在设置中允许先询问再切换输出，不改话筒和音量。";
        MessageBox.Show(this,info,"切换详情",MessageBoxButtons.OK,MessageBoxIcon.Information);
    }

    void BuildDevices(Surface page)
    {
        page.BackColor=Theme.Surface;
        page.Divide=true;
        findButton=Pill(this,"缺少设备？",ButtonLook.Link,"查找未列出的设备",FindMissingDevices);
        findButton.Symbol=Mark.Search;
        Describe(findButton,"查看 Windows 里已禁用、未插入或暂时断开的设备");
        mixerButton=Pill(this,"音量混合器",ButtonLook.Link,"打开 Windows 音量混合器",()=>Process.Start("ms-settings:apps-volume"));
        mixerButton.Symbol=Mark.Mixer;
        refreshButton=Pill(this,"刷新",ButtonLook.Link,"刷新设备，F5",RequestRefresh);
        refreshButton.Symbol=Mark.Refresh;
        Describe(refreshButton,"重新查找设备  F5");
        status=Cap(this,"",9.5f,false,Tone.Muted);
        status.AccessibleRole=AccessibleRole.StatusBar;
        historyButton=Pill(this,"切换记录",ButtonLook.Link,"切换记录与撤销",ShowDecisions);
        historyButton.Symbol=Mark.History;
        Describe(historyButton,"查看切换记录，撤销上一次自动切换");
        for (int f=0;f<2;f++) BuildLane(page,f);
        communication=new Surface { Rule=true };
        page.Controls.Add(communication);
        commTitle=Cap(communication,"通话设备",10.5f,true,Tone.Ink);
        for (int f=0;f<2;f++) {
            int flow=f;
            callLabel[f]=Cap(communication,f==0 ? "输出" : "输入",9.5f,false,Tone.Muted);
            calls[f]=Pill(communication,"未指定",ButtonLook.Menu,f==0 ? "选择通话输出" : "选择通话输入",()=>PickCall(flow));
        }
        summary=new Surface { Rule=true };
        page.Controls.Add(summary);
        summaryTitle=Cap(summary,"自动切换",10.5f,true,Tone.Ink);
        summaryReason=Cap(summary,"正在读取设备…",9.5f,false,Tone.Muted);
        summaryAction=Pill(summary,"接受建议",ButtonLook.Solid,"接受建议",AcceptOffer);
        summaryAction.Visible=false;
        detailsButton=Pill(summary,"详情",ButtonLook.Link,"查看自动切换判断依据",ShowBasis);
        detailsButton.Symbol=Mark.Info;
    }
    void RequestRefresh()
    {
        refreshing=true;
        refreshButton.Text="刷新中";
        refreshButton.Enabled=false;
        bus.Publish(ScanReason.Refresh);
    }
    void EndRefresh()
    {
        refreshing=false;
        refreshButton.Enabled=true;
        refreshButton.Text="刷新";
    }
    void PickCall(int flow)
    {
        var options=ports[flow].Where(p=>p.Available).ToList();
        string actual=flow==0 ? defaultOut : defaultIn;
        var roles=flow==0 ? expectedOutputs : expectedInputs;
        if (options.Count==0 || roles==null) return;
        var current=options.FirstOrDefault(p=>Same(p.Port.Id,actual));
        if (current==null) { Fail("请先选择默认设备。"); return; }
        int active=options.FindIndex(p=>Same(p.Port.Id,roles[2]));
        var names=options.Select(p=>p.Title).ToList();
        names.Insert(0,"跟随默认"+(flow==0 ? "输出" : "输入"));
        int index=FollowsDefault(flow,roles) ? 0 : active<0 ? -1 : active+1;
        ThemedMenu.Choose(calls[flow],names,index,n=>{
            if (n==0) RequestSwitch(current.Port,RouteScope.Follow);
            else RequestSwitch(options[n-1].Port,RouteScope.Calls);
        });
    }
    void BuildLane(Surface page,int f)
    {
        int flow=f;
        string label=f==0 ? "输出" : "输入";
        lane[f]=new Surface { Deck=true,Divider=f==1 };
        page.Controls.Add(lane[f]);
        laneName[f]=Cap(lane[f],"默认"+label,10f,true,Tone.Ink);
        laneName[f].FixedInk=Theme.DeckLabel;
        activeName[f]=Cap(lane[f],"正在读取…",14.5f,true,Tone.Ink);
        activeName[f].FixedInk=Theme.DeckInk;
        activeName[f].AccessibleName="默认"+label;
        meter[f]=new LevelMeter { AccessibleName=label+"峰值电平" };
        lane[f].Controls.Add(meter[f]);
        mute[f]=new PillButton { Text="静音",Kind=ButtonLook.Deck,Symbol=f==0 ? Mark.Speaker : Mark.Mic,
            Enabled=false,AccessibleName=label+"静音" };
        mute[f].Click+=delegate { SetCurrentMute(flow,!mute[flow].On); };
        lane[f].Controls.Add(mute[f]);
        laneValue[f]=Cap(lane[f],"—",29f,false,Tone.Ink);
        laneValue[f].Align=ContentAlignment.MiddleRight;
        laneValue[f].Numeric=true;
        laneValue[f].FixedInk=Theme.DeckInk;
        unit[f]=Cap(lane[f],"%",11f,false,Tone.Ink);
        unit[f].Numeric=true; unit[f].FixedInk=Theme.DeckLabel;
        volume[f]=new FlatSlider { AccessibleName=label+"音量",Fader=true,Enabled=false };
        writers[f]=new VolumeWriter(audio,flow,(id,n)=>{
            if (closing || IsDisposed || chosen[flow]==null || !Same(id,chosen[flow].Id)) return;
            levelRevision[flow]++;
            if (!volume[flow].Dragging) {
                volume[flow].Set(n); laneValue[flow].Text=n.ToString();
            }
            if (quick!=null && !quick.IsDisposed) quick.Sync(flow,n,mute[flow].Enabled ? (bool?)mutedState[flow] : null);
            var group=groups.FirstOrDefault(g=>!g.Virtual && ContainsId(g.Outputs,id));
            if (flow==0 && group!=null) QueueComfort(group.Key,id,n,1500);
        },message=>{
            if (closing || IsDisposed) return;
            volume[flow].CancelDrag(); Fail(message); bus.Publish(ScanReason.Refresh);
        });
        volume[f].ValueChanged+=delegate { ChangeLevel(flow,volume[flow].Value,volume[flow].Dragging); };
        volume[f].DragEnded+=delegate { writers[flow].Flush(); };
        lane[f].Controls.Add(volume[f]);

        listTitle[f]=Cap(page,"切换"+label,10.5f,true,Tone.Ink);
        listCount[f]=Cap(page,"",9f,false,Tone.Muted);
        lists[f]=new DeviceList(flow,hints);
        lists[f].Chosen+=row=>SetDefault(row.Port);
        lists[f].Inspected+=row=>Act(()=>InspectPort(row),false);
        page.Controls.Add(lists[f]);
    }

    void ChangeLevel(int flow,int value,bool dragging)
    {
        if (chosen[flow]==null) return;
        quietUntil=clock.ElapsedMilliseconds+30000;
        if (ramp!=null && Same(ramp.Endpoint,chosen[flow].Id)) StopLanding();
        levelRevision[flow]++;
        laneValue[flow].Text=value.ToString();
        writers[flow].Push(value,dragging);
    }
    void SetCurrentMute(int flow,bool desired)
    {
        var port=chosen[flow];
        if (port!=null) SetDefaultMute(port,desired);
    }
    void FitName(int f)
    {
        var name=activeName[f];
        float pt=14.5f;
        while(pt>11 && Theme.Measure(name.Text,Theme.Face(this,pt,FontStyle.Bold))>name.Width) pt-=.5f;
        if (name.Pt!=pt) { name.Pt=pt; name.Invalidate(); }
    }
    void LayoutDevices(Control page)
    {
        int mid=page.Width/2,h=page.Height;
        bool small=h<P(555),tiny=h<P(390);
        int top=P(small ? 116 : 146),head=P(small ? 32 : 45),x=P(24);
        int bottom=h-P(8);
        int row=Math.Min(P(43),Math.Max(P(36),(bottom-top-head)/Math.Max(1,ports[0].Count)));
        int summaryH=P(tiny ? 40 : small ? 59 : 82),commH=P(tiny ? 80 : small ? 108 : 144);
        int callY=h-commH-summaryH;
        for (int f=0;f<2;f++) {
            int start=f*mid,cw=f==0 ? mid : page.Width-mid;
            int pad=P(26),iw=cw-2*pad;
            lane[f].SetBounds(start,0,cw,top);
            int y=P(small ? 8 : 15),buttonW=P(92);
            laneName[f].SetBounds(pad,y,P(66),P(28));
            meter[f].SetBounds(pad+P(74),y,Math.Min(P(122),Math.Max(0,iw-buttonW-P(89))),P(28));
            mute[f].SetBounds(cw-pad-buttonW,y,buttonW,P(28));
            int baseY=top-P(small ? 77 : 94);
            activeName[f].SetBounds(pad,baseY,Math.Max(0,iw-P(107)),P(38));
            FitName(f);
            laneValue[f].Pt=small ? 25f : 29f;
            laneValue[f].SetBounds(cw-pad-P(104),baseY-P(small ? 2 : 8),P(83),P(small ? 41 : 51));
            unit[f].SetBounds(cw-pad-P(17),baseY+P(10),P(19),P(24));
            volume[f].SetBounds(pad-P(10),top-P(small ? 45 : 53),iw+P(20),P(39));
            listTitle[f].SetBounds(start+x,top+P(2),P(64),head-P(2));
            listCount[f].SetBounds(start+x+P(69),top+P(3),P(65),head-P(3));
            int room=(f==0 ? bottom : callY-P(small ? 4 : 6))-top-head;
            int count=ports[f].Count;
            int itemHeight=row;
            if (count>0 && room/count>=P(31)) itemHeight=Math.Min(row,room/count);
            int full=Math.Max(1,room/Math.Max(1,itemHeight));
            if (count>full) itemHeight=Math.Min(P(43),room/full);
            lists[f].RowHeight=Math.Max(P(30),itemHeight);
            lists[f].SetBounds(start+P(14),top+head,cw-P(28),Math.Max(P(36),count>full ? full*itemHeight : room));
        }
        int left=mid+x,width=page.Width-left-x;
        communication.SetBounds(left,callY,width,commH);
        commTitle.Visible=!tiny;
        commTitle.SetBounds(0,P(small ? 2 : 9),width,P(28));
        for(int f=0;f<2;f++) {
            int cy=P(tiny ? 6+36*f : small ? 32+36*f : 44+44*f),ch=P(small ? 31 : 35);
            int start=P(tiny ? 68 : 58);
            callLabel[f].Text=(tiny ? "通话" : "")+(f==0 ? "输出" : "输入");
            callLabel[f].SetBounds(0,cy,start-P(5),ch);
            calls[f].SetBounds(start,cy,width-start,ch);
        }
        summary.SetBounds(left,h-summaryH,width,summaryH);
        int sy=P(tiny ? 6 : small ? 2 : 10);
        summaryReason.Visible=!tiny;
        summaryTitle.SetBounds(0,sy,width-P(tiny && summaryAction.Visible ? 190 : 98),P(28));
        detailsButton.SetBounds(width-P(88),sy,P(88),P(28));
        summaryReason.SetBounds(0,sy+P(26),Math.Max(0,width-(summaryAction.Visible ? P(106) : 0)),P(27));
        summaryAction.SetBounds(width-P(tiny ? 188 : 100),sy+P(tiny ? 0 : 28),P(tiny ? 92 : 100),P(29));
    }
}

internal sealed class Surface : Panel
{
    public bool Deck,Divider,Divide,Rule;
    public Surface()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw,true);
        BackColor=Theme.Window;
    }
    protected override void OnPaintBackground(PaintEventArgs e)
    {
        using(var back=new SolidBrush(Deck ? Theme.Deck : Rule || Divide ? Theme.Surface : BackColor))
            e.Graphics.FillRectangle(back,e.ClipRectangle);
        using(var line=new Pen(Deck ? Theme.DeckRule : Theme.Border)) {
            if (Divider) e.Graphics.DrawLine(line,0,0,0,Height);
            if (Divide) e.Graphics.DrawLine(line,Width/2,0,Width/2,Height);
            if (Rule) e.Graphics.DrawLine(line,0,0,Width,0);
        }
    }
}
