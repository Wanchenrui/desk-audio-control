using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

// Device page: the list on the left, the selected device with its playback and recording lanes on the right.
internal sealed partial class AudioPanel
{
    DeviceList devices;
    ToggleSwitch showAll;
    Caption counts, status, heroName, heroDetail;
    readonly ToolTip hints=new ToolTip { AutoPopDelay=16000,InitialDelay=450,ReshowDelay=100 };
    Card heroCard,summary;
    Caption summaryTitle,summaryReason;
    PillButton summaryAction,detailsButton,historyButton;
    SceneSignals observed;
    long updateSummaryAt;
    string lastDecision;
    void Describe(Control item,string text)
    {
        item.AccessibleDescription=text;
        if (hints.GetToolTip(item)!=text) hints.SetToolTip(item,text);
    }
    string GuardSummary(SwitchGuard guard)
    {
        if (guard.Code=="virtual_monitor") return virtualOffers && preferNew ? "虚拟输入有系统会话，切换输出需要确认" : "非默认虚拟输入有系统会话，保留当前输出";
        if (guard.Code=="capture") return "检测到录音，暂停智能切换";
        if (guard.Code=="shared_playback") return "播放用途不明，切换前需确认";
        return guard.Reason;
    }
    void UpdateSummary()
    {
        if (summary==null || offerButton==null) return;
        var guard=observed==null ? null : SwitchGuard.Evaluate(observed);
        bool offer=offerButton.Enabled && pendingRoute!=null;
        string scene=scenes.Current ?? "识别中";
        int wait=(int)Math.Ceiling((quietUntil-clock.ElapsedMilliseconds)/1000.0);
        string state=!preferNew ? "手动模式" : offer ? "等待确认" : guard==null ? "读取中" :
            guard.Blocked || (guard.Code=="virtual_monitor" && !virtualOffers) ? "保护中" : wait>0 ? "保留选择" : guard.MaxLevel==1 ? "仅建议" : "智能切换";
        string why=guard==null ? "正在读取默认端口和会话" : GuardSummary(guard);
        summaryTitle.Text=scene+"  ·  "+state;
        summaryTitle.Role=!preferNew ? Tone.Ink : state=="保护中" ? Tone.Warn : Tone.Accent;
        summaryReason.Text=offer ? "建议使用 "+pendingRoute.Evidence.Winner().Name :
            preferNew && wait>0 && guard!=null && !guard.Blocked ? "刚刚切换了设备，"+wait+" 秒内保留当前选择" :
            why ?? (!preferNew ? "启用智能切换后可按场景推荐设备" : lastDecision ?? "设备接入或场景稳定后重新评估");
        summaryAction.Text=offer ? "确认切换 "+Math.Max(1,(int)Math.Ceiling((offerUntil-clock.ElapsedMilliseconds)/1000.0))+"s" : "切换设置";
        summaryAction.Kind=offer ? ButtonLook.Solid : ButtonLook.Soft;
        summary.Selected=offer;
        Describe(summaryReason,summaryReason.Text);
        summaryAction.AccessibleName=summaryAction.Text+(offer ? " · "+pendingRoute.Evidence.Winner().Name : "");
        sceneStatus.Text=scene+"  ·  "+state;
        sceneStatus.Role=summaryTitle.Role;
        if (policyNote!=null) {
            policyNote.Text=why ?? (preferNew ? "根据设备状态、场景和保持满 30 秒的选择评分" : "已关闭智能切换，可手动选择默认设备");
            policyNote.Role=guard!=null && guard.Blocked ? Tone.Warn : Tone.Muted;
            Describe(policyNote,policyNote.Text);
        }
    }
    void ShowBasis()
    {
        var signals=observed;
        if (signals==null) { Notify("正在识别音频设备"); return; }
        var guard=SwitchGuard.Evaluate(signals);
        string info=summaryTitle.Text+"\r\n"+(guard.Reason ?? "当前未检测到占用保护")+
            (signals.CaptureLabel==null ? "" : "\r\n活动输入  "+signals.CaptureLabel)+
            "\r\n播放会话  "+signals.Sessions+"    当前策略  "+(preferNew ? autonomyLabels[autonomy+1] : "手动")+
            "\r\n\r\n默认播放  "+NameFor(defaultOut,0)+"\r\n默认录音  "+NameFor(defaultIn,1)+
            (lastDecision==null ? "" : "\r\n\r\n最近一次判断\r\n"+lastDecision)+
            "\r\n\r\n手动选择保持 30 秒后才计入偏好。试听、导入记录和已撤销的短暂切换不会提高自动等级。";
        if (guard.Code=="virtual_monitor") info+="\r\n当前虚拟输入非默认，活动进程与 Windows Audio 服务一致。默认保留输出，可在切换设置开启需确认的建议。保留输入和音量。";
        MessageBox.Show(this,info,"当前判断依据",MessageBoxButtons.OK,MessageBoxIcon.Information);
    }
    HeroTile hero;
    PillButton roleButton, balance, fx,eqShortcut;
    readonly Card[] lane = new Card[2];
    readonly Caption[] laneName = new Caption[2], laneValue = new Caption[2];
    readonly PillButton[] picker = new PillButton[2], route = new PillButton[2], mute = new PillButton[2];
    readonly FlatSlider[] volume = new FlatSlider[2];
    readonly LevelMeter[] meter = new LevelMeter[2];
    readonly AudioCore.PeakMeter[] peaks = { new AudioCore.PeakMeter(), new AudioCore.PeakMeter() };
    readonly AudioItem[] chosen = new AudioItem[2];
    readonly List<AudioItem>[] choices = new List<AudioItem>[] { new List<AudioItem>(), new List<AudioItem>() };

    void BuildDevices(Control page)
    {
        counts = Cap(page, "", 14f, true, Tone.Ink);
        showAll = new ToggleSwitch { Text = "显示其他接口", AccessibleName = "显示其他接口" };
        showAll.CheckedChanged += delegate { portSignature = null; bus.Publish(ScanReason.Refresh); };
        page.Controls.Add(showAll);
        devices = new DeviceList();
        devices.SelectionChanged += delegate { ShowSelection(); };
        page.Controls.Add(devices);
        status = Cap(this,"",9f,false,Tone.Muted);
        status.AccessibleRole=AccessibleRole.StatusBar;
        historyButton=Pill(this,"时间线与撤销",ButtonLook.Soft,"查看时间线与撤销",ShowDecisions);
        summary=new Card();
        page.Controls.Add(summary);
        summaryTitle=Cap(summary,"识别中",10.5f,true,Tone.Good);
        summaryReason=Cap(summary,"",9f,false,Tone.Muted);
        summaryReason.Wrap=true;
        summaryAction=Pill(summary,"切换设置",ButtonLook.Soft,"切换设置或确认当前建议",delegate {
            if (pendingRoute==null) rail.Index=1; else AcceptOffer();
        });
        detailsButton=Pill(summary,"判断依据",ButtonLook.Ghost,"查看判断依据和占用端口",ShowBasis);
        Describe(rail,"Ctrl + 1 至 4 切换页面，F5 刷新设备");
        Describe(showAll,"显示隐藏的板载、显示器和虚拟端口");
        heroCard = new Card();
        page.Controls.Add(heroCard);
        hero = new HeroTile();
        heroCard.Controls.Add(hero);
        heroName = Cap(heroCard, "", 11.5f, true, Tone.Ink);
        heroDetail = Cap(heroCard, "", 9f, false, Tone.Muted);
        roleButton = new PillButton { Text = "识别用途", Kind = ButtonLook.Soft, AccessibleName = "设备用途" };
        roleButton.Click += delegate { PickRole(); };
        heroCard.Controls.Add(roleButton);
        eqShortcut=Pill(heroCard,"耳机 EQ",ButtonLook.Soft,"查看此端口的耳机 EQ",delegate {
            var port=Chosen(0);
            rail.Index=TunePageIndex; SelectTuneTab(2);
            if (port!=null) {
                var target=outputBox.Items.Cast<TuneEndpoint>().FirstOrDefault(p=>Same(p.Port.Id,port.Id));
                if (target!=null) outputBox.SelectedItem=target;
            }
        });
        for (int f = 0; f < 2; f++) BuildLane(page, f);
    }

    void BuildLane(Control page, int f)
    {
        int flow = f;
        string word = f == 0 ? "播放" : "录音";
        lane[f] = new Card();
        page.Controls.Add(lane[f]);
        laneName[f] = Cap(lane[f], word, 11f, true, Tone.Ink);
        picker[f] = new PillButton { Kind = ButtonLook.Ghost, Glyph = "", AccessibleName = word + "端口" };
        picker[f].Click += delegate { PickPort(flow); };
        lane[f].Controls.Add(picker[f]);
        volume[f] = new FlatSlider { AccessibleName = word + "音量" };
        volume[f].ValueChanged += delegate
        {
            if (busy) return;
            Act(() =>
            {
                var p = Chosen(flow);
                if (p == null) return;
                int n = volume[flow].Value;
                quietUntil = clock.ElapsedMilliseconds + 30000;
                if (ramp!=null && Same(ramp.Endpoint,p.Id)) StopLanding();
                audio.SetLevel(p.Id,n);
                n=audio.Level(p.Id);
                if (!volume[flow].Dragging) volume[flow].Set(n);
                if (flow==0 && Selected()!=null && !Selected().Virtual) QueueComfort(Selected().Key,p.Id,n,1500);
                laneValue[flow].Text = n + " %";
            }, false);
        };
        lane[f].Controls.Add(volume[f]);
        laneValue[f] = Cap(lane[f], "—", 10f, true, Tone.Ink);
        laneValue[f].Align = ContentAlignment.MiddleRight;
        meter[f] = new LevelMeter();
        lane[f].Controls.Add(meter[f]);
        route[f] = Pill(lane[f], "设为默认", ButtonLook.Soft, word + "设为默认", () => SetDefault(Chosen(flow)));
        mute[f] = Pill(lane[f], "静音", ButtonLook.Soft, word + "静音", () => Toggle(Chosen(flow)));
        if (f == 0)
        {
            balance = Pill(lane[f], "左右平衡…", ButtonLook.Soft, "左右平衡", AdjustBalance);
            fx = Pill(lane[f], "声音增强…", ButtonLook.Soft, "声音增强", Enhancements);
        }
    }

    void PickRole()
    {
        var g = Selected();
        if (g == null) return;
        ThemedMenu.Choose(roleButton, modeText, Array.IndexOf(modes, SmartPolicy.Mode(g)), n =>
            Act(() => { SmartPolicy.SetMode(g, modes[n]); portSignature = null; }));
    }
    void PickPort(int flow)
    {
        var list = choices[flow];
        var g = Selected();
        if (g == null || list.Count == 0) return;
        var names = list.Select(p => p.Name).ToList();
        int current = list.FindIndex(p => chosen[flow] != null && Same(p.Id, chosen[flow].Id));
        ThemedMenu.Choose(picker[flow], names, current, n => Act(() =>
        {
            chosen[flow] = list[n];
            SmartPolicy.Remember(g, flow, list[n].Id);
            RefreshLevels();
        }, false));
    }

    void LayoutDevices(Control page)
    {
        int pad = P(28), gap = P(20), vgap = P(12), w = page.Width, h = page.Height;
        counts.SetBounds(pad, P(20), Math.Max(0, w - 2 * pad - P(210)), P(34));
        showAll.SetBounds(w - pad - P(190), P(22), P(190), P(30));
        int top = P(64), bottom = h - P(6);
        int listW = Math.Max(P(250), (w - 2 * pad - gap) * 41 / 100);
        int summaryH=P(144);
        devices.SetBounds(pad,top,listW,Math.Max(0,bottom-top-summaryH-vgap));
        summary.SetBounds(pad,bottom-summaryH,listW,summaryH);
        summaryTitle.SetBounds(P(16),P(10),listW-P(32),P(28));
        summaryReason.SetBounds(P(16),P(40),listW-P(32),P(48));
        int actionW=(listW-P(40))/2;
        summaryAction.SetBounds(P(16),P(96),actionW,P(32));
        detailsButton.SetBounds(P(24)+actionW,P(96),actionW,P(32));
        int x = pad + listW + gap, cw = Math.Max(0, w - x - pad);
        int heroH = P(112), rem = Math.Max(0, bottom - top - heroH - 2 * vgap);
        int playH = Math.Max(P(150), rem / 2), capH = Math.Max(P(150), rem - playH);
        heroCard.SetBounds(x, top, cw, heroH);
        lane[0].SetBounds(x, top + heroH + vgap, cw, playH);
        lane[1].SetBounds(x, top + heroH + vgap + playH + vgap, cw, capH);
        int textW = Math.Max(0, cw - P(92) - P(18));
        hero.SetBounds(P(18), (heroH - P(60)) / 2, P(60), P(60));
        heroName.SetBounds(P(92), P(9), textW, P(30));
        heroDetail.SetBounds(P(92), P(40), textW, P(22));
        int roleWidth=Math.Min(P(250),Math.Max(P(80),textW-P(94)));
        roleButton.SetBounds(P(92),P(70),roleWidth,P(30));
        eqShortcut.SetBounds(roleButton.Right+P(6),P(70),Math.Min(P(88),Math.Max(0,textW-roleWidth-P(6))),P(30));
        for (int f = 0; f < 2; f++)
        {
            int m = P(18), iw = Math.Max(0, cw - 2 * m), ch = lane[f].Height;
            int rows = P(32) + P(32) + P(12) + P(32);
            int ig = Math.Max(P(8), Math.Min(P(22), (ch - rows - P(20)) / 3));
            int y = Math.Max(P(10), (ch - rows - 3 * ig) / 2);
            laneName[f].SetBounds(m, y, P(56), P(32));
            picker[f].SetBounds(m + P(60), y, Math.Max(0, iw - P(60)), P(32));
            y += P(32) + ig;
            volume[f].SetBounds(m - P(10), y, Math.Max(0, iw - P(50)), P(32));
            laneValue[f].SetBounds(cw - m - P(56), y, P(56), P(32));
            y += P(32) + ig;
            meter[f].SetBounds(m, y, iw, P(12));
            y += P(12) + ig;
            PillButton[] row = f == 0 ? new PillButton[] { route[0], mute[0], balance, fx } : new PillButton[] { route[1], mute[1] };
            int bg = P(8), bw = (iw - (row.Length - 1) * bg) / row.Length, by = y;
            if (f == 1) bw = Math.Min(bw, P(150));
            // Playback has four labels of different length: each gets its own width, and the spare room is shared evenly.
            int[] label = f == 0 ? new[] { P(58), P(44), P(72), P(72) } : null;
            int labels = 0;
            if (label != null) foreach (int v in label) labels += v;
            bool fit = label != null && labels + (row.Length - 1) * bg <= iw;
            int spare = fit ? (iw - (row.Length - 1) * bg - labels) / row.Length : 0;
            int px = m;
            for (int i = 0; i < row.Length; i++)
            {
                int bwi = fit ? label[i] + spare : bw;
                row[i].SetBounds(px, by, bwi, P(32)); px += bwi + bg;
            }
        }
    }
}

// Plain page background that hosts one page of the window.
internal sealed class Surface : Panel
{
    public Surface()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Window;
    }
}

// Rounded icon tile for the selected device. Live fills it with the accent color.
internal sealed class HeroTile : UiControl
{
    public string Glyph = "";
    public bool Live;
    public HeroTile() { SetStyle(ControlStyles.Selectable, false); TabStop = false; }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; Theme.Quality(g);
        Theme.Fill(g, new RectangleF(0, 0, Width, Height), 16 * Theme.K(this), Live ? Theme.Accent : Theme.SurfaceHi);
        Theme.Draw(g, Glyph, Theme.Icons(22f), ClientRectangle, Live ? Theme.OnAccent : Theme.Accent, TextFormatFlags.HorizontalCenter);
    }
}
