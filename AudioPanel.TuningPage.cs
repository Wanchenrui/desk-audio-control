using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed partial class AudioPanel
{
    sealed class TuneEndpoint
    {
        public SmartGroup Group;
        public AudioItem Port;
        public override string ToString() { return (Port.Name??"").IndexOf(Group.Name,StringComparison.OrdinalIgnoreCase)>=0 ? Port.Name : Group.Name+" · "+Port.Name; }
    }
    readonly string[] tuningTabs={"音量与淡入","麦克风检查","耳机 EQ"};
    readonly PillButton[] tuningNav=new PillButton[3];
    readonly Surface[] tuneCards=new Surface[3];
    readonly EqPlot eqPlot=new EqPlot();
    readonly ComboBox outputBox=new ComboBox(), inputBox=new ComboBox(), modelBox=new ComboBox();
    Caption comfortHeading,micHeading,portLabel,tuneFeedback,comfortState,doctorText,modelStatus;
    PillButton referenceButton,learnButton,forgetButton,restoreOutput,diagnoseButton,repairButton,restoreInput,listenA,listenB,exportEq,stopAudio,pickModel,portButton;
    ToggleSwitch enableLanding;
    EqTable filterList;
    FlatSlider strength,phoneCap;
    Caption strengthLabel,capLabel,apoStatus;
    PillButton applyEq,restoreEq,measureEq;
    TuningStream.BandReading dryBands;
    string dryEndpoint;
    int dryLevel,dryRate;
    EqPlan eqPlan;
    EqPreset plannedPreset;
    EqCandidate[] suggested=new EqCandidate[0];
    string eqMatchReason,apoApplied,apoError;
    ApoBridge apo;
    bool apoManaged;
    int tuneTab;
    Panel tunePage;
    bool filling;
    readonly Task<EqPreset[]> catalogTask=Task.Run(()=>EqPreset.Load());
    EqPreset[] presets;
    async void AttachCatalog()
    {
        try {
            var items=await catalogTask;
            if (closing || IsDisposed) return;
            presets=items;
            modelBox.Items.AddRange(items);
            if (TuneOut!=null) MatchPreset();
            RefreshTuneActions();
        }
        catch (Exception e) { if (!closing && !IsDisposed) Fail("无法载入 EQ 预设 · "+e.Message); }
    }
    MicReport diagnosis;
    string diagnosedPort;
    int diagnosedLevel;
    CancellationTokenSource tuningJob;

    TuneEndpoint TuneOut { get { return outputBox.SelectedItem as TuneEndpoint; } }
    TuneEndpoint TuneIn { get { return inputBox.SelectedItem as TuneEndpoint; } }
    EqPreset Preset { get { return modelBox.SelectedItem as EqPreset; } }
    PillButton TuneButton(Control parent,string label,Action action)
    {
        var button=new PillButton { Text=label,AccessibleName=label,Kind=ButtonLook.Soft };
        button.Click+=delegate {
            try { action(); } catch (Exception e) { TuneMessage(e.Message,true); }
            RefreshTuneActions();
        };
        parent.Controls.Add(button); return button;
    }
    long nextTunePoll,tuneHintAt;
    void UpdateTuneHint(SwitchGuard guard)
    {
        if (tuningJob!=null || clock.ElapsedMilliseconds<tuneHintAt) return;
        bool warning=true;
        string message;
        switch(guard==null ? "checking" : guard.Code) {
            case "checking": message="正在检查设备占用…"; break;
            case "away": message="离开期间，试听和录音检查已暂停。"; break;
            case "virtual_monitor": message="虚拟线路"+(String.IsNullOrEmpty(observed.CaptureLabel) ? "" : " "+observed.CaptureLabel)+" 在用，暂缓试听和检查。"; break;
            case "capture": message="正在录音，录音结束后再试听或检查。"; break;
            case "call": message="通话中，暂缓试听和检查。"; break;
            case "camera": message="摄像头正在使用，暂缓试听和检查。"; break;
            case "shared_playback": message="通话输出正被使用，试听和检查已暂停。"; break;
            case "usage_unknown": message="正在确认设备是否空闲，暂缓试听和检查。"; break;
            default:
                warning=false;
                message=tuneTab==2 ? "试听前请核对耳机型号和音量。按 Esc 停止。" :
                    tuneTab==1 ? "按 Esc 可随时结束检查。" : "参考音持续 2 秒，按 Esc 可提前停止。";
                break;
        }
        tuneFeedback.Role=warning ? Tone.Warn : Tone.Muted;
        tuneFeedback.Text=message;
        Describe(tuneFeedback,message);
    }
    void TuneMessage(string message,bool error=false)
    {
        tuneHintAt=String.IsNullOrEmpty(message) ? 0 : clock.ElapsedMilliseconds+4400;
        Describe(tuneFeedback,message);
        tuneFeedback.Text=message; tuneFeedback.Role=error ? Tone.Warn : Tone.Good;
    }
    static void AddBox(Control parent,ComboBox box,string name)
    {
        box.DropDownStyle=ComboBoxStyle.DropDownList; box.AccessibleName=name;
        box.Font=Theme.Face(parent,10f); parent.Controls.Add(box);
    }
    void BuildTuning(Panel page)
    {
        tunePage=page; page.AutoScroll=true;
        page.BackColor=Theme.Surface;
        for(int i=0;i<3;i++) {
            int tab=i; tuningNav[i]=TuneButton(page,tuningTabs[i],()=>SelectTuneTab(tab));
            tuningNav[i].Kind=ButtonLook.Link;
            tuneCards[i]=new Surface { BackColor=Theme.Surface,Rule=i==2 }; page.Controls.Add(tuneCards[i]);
        }
        BuildTuneLevel(page);
        portLabel=Cap(page,"播放设备",9.5f,false,Tone.Muted);
        AddBox(page,outputBox,"调优播放端口"); AddBox(page,inputBox,"诊断录音端口");
        outputBox.Visible=inputBox.Visible=false; // The boxes keep the selection; portButton is what the user sees.
        portButton=TuneButton(page,"选择端口",ChoosePort); portButton.Kind=ButtonLook.Menu;
        tuneFeedback=Cap(page,"",9f,false,Tone.Muted); tuneFeedback.Wrap=true;
        var landing=tuneCards[0];
        comfortHeading=Cap(landing,"播放音量",12.5f,true,Tone.Ink);
        enableLanding=Switch(landing,"切换输出时匹配音量，耳机从低音量淡入",tuneEnabled,on=>{
            try {
                LocalSettings.Put("EnableTuning",on ? "1" : "0"); tuneEnabled=on;
                if (!on) { StopLanding(); learnPort=null; }
                TuneMessage(on ? "已启用，下次用桌面音频切换输出时生效" : "已关闭自动调音，可单独还原上次修改");
            } catch (Exception e) { enableLanding.Set(tuneEnabled); TuneMessage(e.Message,true); }
        });
        comfortState=Cap(landing,"",10f,false,Tone.Ink); comfortState.Wrap=true;
        comfortState.TextChanged+=delegate { LayoutTuning(page); };
        referenceButton=TuneButton(landing,"播放参考音",()=>StartTuningJob(false,false));
        referenceButton.Symbol=Mark.Speaker;
        learnButton=TuneButton(landing,"记住当前音量",delegate {
            var p=TuneOut;
            if (ramp!=null || audio.Muted(p.Port.Id) || audio.Level(p.Port.Id)==0) throw new InvalidOperationException("请在淡入结束后选择非静音的合适的音量");
            RememberLevel(p.Group.Key,p.Port.Id,audio.Level(p.Port.Id)); learnPort=null; TuneMessage("已记录该设备的舒适音量");
        });
        forgetButton=TuneButton(landing,"清除音量记录",delegate {
            levels.Forget(TuneOut.Group.Key); learnPort=null; TuneMessage("已清除该设备的音量记录");
        });
        phoneCap=new FlatSlider { Minimum=1,Maximum=60,AccessibleName="耳机音量上限" };
        landing.Controls.Add(phoneCap); capLabel=Cap(landing,"",9f,false,Tone.Muted);
        phoneCap.ValueChanged+=delegate { if (TuneOut!=null) {
            StageSlider("HeadphoneCeiling/"+TuneOut.Group.Key,phoneCap.Value);
            UpdateComfort(TuneOut);
        } };
        restoreOutput=TuneButton(landing,"还原上次音量",()=>RestoreTuned(TuneOut));
        learnButton.Kind=ButtonLook.Solid; forgetButton.Kind=ButtonLook.Ghost; restoreOutput.Kind=ButtonLook.Ghost;

        var mic=tuneCards[1];
        micHeading=Cap(mic,"录音检查",12.5f,true,Tone.Ink);
        doctorText=Cap(mic,"",10f,false,Tone.Ink); doctorText.Wrap=true; doctorText.TopAligned=true;
        doctorText.TextChanged+=delegate { LayoutTuning(page); };
        diagnoseButton=TuneButton(mic,"开始检查",()=>StartTuningJob(true,false));
        diagnoseButton.Kind=ButtonLook.Solid; diagnoseButton.Symbol=Mark.Mic;
        repairButton=TuneButton(mic,"调整输入音量",ApplyMicFix);
        restoreInput=TuneButton(mic,"还原输入音量",()=>RestoreTuned(TuneIn));

        var eq=tuneCards[2];
        modelStatus=Cap(eq,"",9f,false,Tone.Muted); modelStatus.Wrap=true;
        AddBox(eq,modelBox,"测量预设型号"); modelBox.Visible=false; // Keeps the selection; ModelPicker is what the user sees.
        pickModel=TuneButton(eq,"选择耳机型号",ChooseModel); pickModel.Kind=ButtonLook.Menu;
        modelBox.Items.Add("选择实物型号…");
        modelBox.SelectedIndexChanged+=delegate {
            if (filling) return;
            CancelTuningJob();
            try {
                if (TuneOut!=null) LocalSettings.Put("EqModel/"+TuneOut.Group.Key+"/"+TuneOut.Port.Id,Preset==null ? "-" : Preset.Model);
                eqMatchReason="手动选择";
            } catch (Exception error) { TuneMessage(error.Message,true); }
            RefreshTuneActions();
        };
        filterList=new EqTable();
        eq.Controls.Add(filterList); eq.Controls.Add(eqPlot);
        listenA=TuneButton(eq,"试听原声",()=>StartTuningJob(false,false));
        listenB=TuneButton(eq,"试听均衡效果",()=>StartTuningJob(false,true));
        exportEq=TuneButton(eq,"导出参数…",ExportPreset);
        strength=new FlatSlider { AccessibleName="EQ 强度" }; eq.Controls.Add(strength);
        strengthLabel=Cap(eq,"",9f,true,Tone.Ink);
        strength.ValueChanged+=delegate {
            if (TuneOut==null) return;
            StageSlider("EqStrength/"+TuneOut.Group.Key,strength.Value);
            RefreshTuneActions();
        };
        apoStatus=Cap(eq,"",9f,false,Tone.Muted); apoStatus.Wrap=true;
        applyEq=TuneButton(eq,"应用到此端口",()=>ChangeEq(true));
        restoreEq=TuneButton(eq,"还原 EQ",()=>ChangeEq(false));
        measureEq=TuneButton(eq,"测量参考音",MeasureEq);
        phoneCap.MouseUp+=delegate { SaveSliders(); };
        strength.MouseUp+=delegate { SaveSliders(); };
        stopAudio=TuneButton(page,"停止",CancelTuningJob);
        stopAudio.Kind=ButtonLook.Solid;
        Describe(stopAudio,"按 Esc 立即停止播放或检查");
        outputBox.SelectedIndexChanged+=delegate { if (!filling) { CancelTuningJob(); MatchPreset(); ReadApoStatus(); RefreshTuneActions(); } };
        inputBox.SelectedIndexChanged+=delegate { if (!filling) { CancelTuningJob(); diagnosis=null; RefreshTuneActions(); } };
        SelectTuneTab(0);
    }
    void SelectTuneTab(int tab)
    {
        if (tuneTab!=tab) { SaveSliders(); CancelTuningJob(); tunePage.AutoScrollPosition=Point.Empty; }
        if (tab==2) ReadApoStatus();
        tuneTab=tab; tuneDeck.Visible=tab!=2; if (tunePage!=null) LayoutTuning(tunePage);
        for(int i=0;i<3;i++) { tuneCards[i].Visible=i==tab; tuningNav[i].On=i==tab; }
        portLabel.Text=tab==1 ? "录音设备" : "播放设备";
        TuneMessage(""); RefreshTuneActions(); ReadTuneLevel();
    }
    void LayoutTuning(Panel page)
    {
        bool compact=page.ClientSize.Height<P(510);
        int w=Math.Max(P(480),page.ClientSize.Width),m=P(26),iw=w-2*m;
        int y=page.AutoScrollPosition.Y;
        int tx=m,tabsY=y+P(compact ? 10 : 16),bw=P(w<P(900) ? 102 : 116);
        for(int i=0;i<3;i++) {
            tuningNav[i].SetBounds(tx,tabsY,bw,P(34)); tx+=bw+P(5);
        }
        int sx=Math.Max(tx+P(15),w/2-P(10));
        portLabel.SetBounds(sx,tabsY,P(84),P(34));
        foreach(var box in new[]{outputBox,inputBox}) box.SetBounds(sx+P(88),tabsY,w-sx-m-P(88),P(34));
        portButton.SetBounds(sx+P(88),tabsY,w-sx-m-P(88),P(34));

        int top=y+P(compact ? 55 : 66);
        LayoutTuneLevel(top,w,compact);
        int rowGap=P(compact ? 10 : 17);
        int cardTop=tuneDeck.Bottom;
        comfortHeading.SetBounds(m,P(compact ? 10 : 20),iw,P(34));
        enableLanding.SetBounds(m,comfortHeading.Bottom+P(5),iw,P(36));
        int comfortHeight=Theme.MeasureWrapped(comfortState.Text,Theme.Face(this,comfortState.Pt),iw)+P(4);
        comfortState.SetBounds(m,enableLanding.Bottom+rowGap,iw,comfortHeight);
        capLabel.SetBounds(m,comfortState.Bottom+rowGap,P(112),P(34));
        phoneCap.SetBounds(capLabel.Right+P(6),capLabel.Top,iw-capLabel.Width-P(6),capLabel.Height);
        var actions=new[]{referenceButton,learnButton,forgetButton,restoreOutput};
        int aw=Math.Min(P(145),(iw-3*P(9))/4);
        int ay=(headphonesShown ? phoneCap.Bottom : comfortState.Bottom)+rowGap;
        for (int i=0;i<actions.Length;i++) actions[i].SetBounds(m+i*(aw+P(9)),ay,aw,P(36));
        tuneCards[0].SetBounds(0,cardTop,w,restoreOutput.Bottom+rowGap);

        micHeading.SetBounds(m,P(compact ? 10 : 20),iw,P(34));
        int textHeight=Theme.MeasureWrapped(doctorText.Text,Theme.Face(this,doctorText.Pt),iw)+P(5);
        doctorText.SetBounds(m,micHeading.Bottom+P(12),iw,textHeight);
        int micY=doctorText.Bottom+rowGap;
        diagnoseButton.SetBounds(m,micY,P(140),P(36));
        repairButton.SetBounds(m+P(150),micY,P(164),P(36));
        restoreInput.SetBounds(m+P(324),micY,P(136),P(36));
        tuneCards[1].SetBounds(0,cardTop,w,restoreInput.Bottom+rowGap);

        int modelW=iw*53/100;
        pickModel.SetBounds(m,P(14),modelW,P(35));
        strengthLabel.SetBounds(m+modelW+P(22),P(14),P(78),P(35));
        strength.SetBounds(strengthLabel.Right,P(14),iw-modelW-P(100),P(35));
        modelStatus.SetBounds(m,pickModel.Bottom+P(3),iw,P(33));
        bool hasApo=apo!=null || apoError!=null;
        int tableH=Math.Max(P(64),Math.Min(filterList.Wanted(10),page.ClientSize.Height-P(compact ? 323 : 355)+(hasApo ? 0 : P(42))));
        int plotW=Math.Max(P(234),iw*44/100);
        int tY=modelStatus.Bottom+P(4);
        if(eqPlan==null) tableH=Math.Min(tableH,P(100));
        eqPlot.SetBounds(m,tY,eqPlan==null ? iw : plotW,tableH);
        filterList.SetBounds(m+plotW+P(18),tY,iw-plotW-P(18),tableH);
        int by=filterList.Bottom+P(compact ? 6 : 13);
        int buttonWidth=Math.Min(P(196),(iw-P(16))/3);
        PillButton[] eqButtons={listenA,listenB,exportEq,applyEq,restoreEq,measureEq};
        for(int i=0;i<eqButtons.Length;i++)
            eqButtons[i].SetBounds(m+(i%3)*(buttonWidth+P(8)),by+(i/3)*P(42),buttonWidth,P(34));
        applyEq.Visible=restoreEq.Visible=measureEq.Visible=hasApo;
        apoStatus.SetBounds(m,by+P(hasApo ? 81 : 39),iw,P(42));
        tuneCards[2].SetBounds(0,top,w,apoStatus.Bottom+P(3));
        int below=tuneCards[tuneTab].Bottom+P(3);
        tuneFeedback.SetBounds(m,below,iw-P(97),P(compact ? 39 : 46));
        stopAudio.SetBounds(w-m-P(87),below+P(2),P(87),P(34));
    }
    void RefreshTuningPage()
    {
        if (rail.Index!=TunePageIndex) return;
        filling=true;
        try {
            var priorOut=TuneOut; var priorIn=TuneIn;
            FillPorts(outputBox,0,defaultOut); FillPorts(inputBox,1,defaultIn);
            if (!SameEndpoint(priorOut,TuneOut)) { CancelTuningJob(); MatchPreset(); }
            if (!SameEndpoint(priorIn,TuneIn)) { CancelTuningJob(); diagnosis=null; }
        } finally { filling=false; }
        if (tuneTab==2) ReadApoStatus();
        RefreshTuneActions();
    }
    static bool SameEndpoint(TuneEndpoint a,TuneEndpoint b)
    {
        return a==null || b==null ? a==b : Same(a.Port.Id,b.Port.Id) && a.Group.Key==b.Group.Key;
    }
    void FillPorts(ComboBox box,int flow,string current)
    {
        var entries=groups.Where(g=>!g.Virtual).SelectMany(g=>(flow==0 ? g.Outputs : g.Inputs)
            .Select(p=>new TuneEndpoint { Group=g,Port=p })).ToArray();
        if (entries.Select(p=>p.Port.Id+p.Group.Key+p.Port.MixRate+p.ToString()).SequenceEqual(box.Items.Cast<TuneEndpoint>().Select(p=>p.Port.Id+p.Group.Key+p.Port.MixRate+p.ToString()))) return;
        var old=box.SelectedItem as TuneEndpoint;
        box.Items.Clear(); box.Items.AddRange(entries);
        box.SelectedItem=entries.FirstOrDefault(p=>SameEndpoint(p,old)) ?? entries.FirstOrDefault(p=>Same(p.Port.Id,current)) ?? entries.FirstOrDefault();
    }
    void MatchPreset()
    {
        if (presets==null) return;
        var p=TuneOut;
        var saved=p==null ? null : LocalSettings.Get("EqModel/"+p.Group.Key+"/"+p.Port.Id);
        var legacy=p==null ? null : LocalSettings.Get("EqModel/"+p.Group.Key);
        suggested=p==null ? new EqCandidate[0] : EqMatcher.Rank(presets,p.Group.Name,p.Port.Name,p.Port.Bus);
        var match=saved==null ? EqMatcher.Unique(suggested) : presets.FirstOrDefault(eq=>eq.Model==saved);
        eqMatchReason=saved==null && match!=null ? suggested[0].Reason : "该端口已选型号";
        if (saved==null && match==null && legacy!=null) {
            // A pre-v1.5 choice identified the DAC, not necessarily the current headphone.
            var oldModel=presets.FirstOrDefault(eq=>eq.Model==legacy);
            if (oldModel!=null) suggested=new[]{new EqCandidate { Preset=oldModel,Reason="旧设备记录，请确认" }}.Concat(suggested).ToArray();
        }
        if (strength!=null) strength.Set(p==null ? 100 : SliderValue("EqStrength/"+p.Group.Key,100,0,100));
        bool old=filling; filling=true;
        try { modelBox.SelectedIndex=match==null ? 0 : Array.IndexOf(presets,match)+1; }
        finally { filling=old; }
    }
    void UpdateComfort(TuneEndpoint output)
    {
        var now=DateTime.UtcNow;
        bool night=LevelPlanner.Night(now.ToLocalTime().Hour);
        var samples=output==null ? new ComfortSample[0] : levels.Samples(output.Group.Key);
        var local=LevelPlanner.Filter(samples,night,now);
        int limit=LevelPlanner.HeadphoneLimit(local,now,phoneCap.Value);
        bool phones=output!=null && Headphones(output.Group,output.Port.Id);
        bool relayout=headphonesShown!=phones;
        headphonesShown=phones;
        capLabel.Visible=phoneCap.Visible=phones;
        comfortHeading.Text=output==null ? "没有可调节的播放设备" :
            (night ? "夜间音量" : "日间音量")+(local.Length==0 ? "" : "    "+Landing.Percentile(local.Select(s=>s.Level).ToArray(),.5)+"% 中位值");
        string intro=local.Length==0 ? "调到合适的音量，点“记住当前音量”。" :
            "这个时段有 "+local.Length+" 次记录，全天共 "+samples.Length+" 次。";
        if (tuneEnabled) intro+="手动调整后保持一段时间，也会自动记住。";
        if (phones) intro+="\n目前淡入最高到 "+limit+"%。"+(local.Length<3 ?
            "本时段少于 3 次记录，上限不超过 35%。" : "按以往音量和设定上限取较低值。");
        comfortState.Text=output==null ? "接入耳机或扬声器后再调节。" : intro;
        capLabel.Text="设定上限 "+phoneCap.Value+"%";
        if (relayout) LayoutTuning(tunePage);
        forgetButton.Enabled=tuningJob==null && samples.Length>0;
    }
    void RefreshTuneActions()
    {
        if (stopAudio==null) return;
        bool idle=tuningJob==null;
        var output=TuneOut; var input=TuneIn;
        stopAudio.Visible=!idle;
        var guard=observed==null ? null : SwitchGuard.Evaluate(observed);
        bool clear=idle && guard!=null && guard.Reason==null;
        bool canPlay=clear && TunePresent(output);
        learnButton.Enabled=idle && TunePresent(output);
        referenceButton.Enabled=canPlay;
        UpdateTuneHint(guard);
        restoreOutput.Enabled=canPlay && levels.Saved(output.Port.Id)!=null;
        diagnoseButton.Enabled=clear && TunePresent(input);
        micHeading.Text=diagnosis==null ? "检查麦克风" : "本次检查";
        doctorText.Text=diagnosis==null ? "先保持安静，看到提示后，像平常一样说话 3.5 秒。\n会检查音量、削波、底噪、电源嗡声和回声。声音只在内存中分析。"
            : diagnosis.Describe();
        Describe(doctorText,doctorText.Text);
        repairButton.Enabled=clear && TunePresent(input) && diagnosis!=null && diagnosedPort==input.Port.Id && diagnosis.GainDb!=0;
        repairButton.Text=repairButton.Enabled ? "输入音量 "+diagnosis.GainDb.ToString("+0.#;-0.#")+" dB" : "调整输入音量";
        restoreInput.Enabled=clear && TunePresent(input) && levels.Saved(input.Port.Id)!=null;
        phoneCap.Enabled=output!=null && idle;
        phoneCap.Set(output==null ? 60 : SliderValue("HeadphoneCeiling/"+output.Group.Key,60,1,60));
        UpdateComfort(output);
        int rate=output==null || output.Port.MixRate<=0 ? EqPreset.Rate : output.Port.MixRate;
        bool hadPlan=eqPlan!=null;
        bool supported=Preset!=null && EqPlanner.Supported(Preset,rate);
        if (!supported) eqPlan=null;
        else if (Preset!=plannedPreset || eqPlan==null || eqPlan.Strength!=strength.Value || eqPlan.Rate!=rate)
            eqPlan=EqPlanner.Plan(Preset,strength.Value,rate);
        plannedPreset=Preset;
        strength.Enabled=idle && supported; strengthLabel.Text="强度 "+strength.Value+"%";
        listenA.Enabled=listenB.Enabled=canPlay && eqPlan!=null && apoApplied==null && apoError==null;
        exportEq.Enabled=eqPlan!=null;
        applyEq.Enabled=canPlay && eqPlan!=null && apo!=null && apoError==null && output.Port.MixRate>0;
        restoreEq.Enabled=canPlay && apo!=null && apoError==null && apoManaged;
        bool matches=eqPlan!=null && apoApplied==eqPlan.Filter.Model+" · "+eqPlan.Strength+"%";
        measureEq.Enabled=canPlay && apo!=null && apoError==null && supported &&
            (apoApplied==null || (matches && dryBands!=null && dryEndpoint==output.Port.Id));
        measureEq.Text=apoApplied==null ? "测量应用前" : "测量应用后";
        apoStatus.Text=apoError ?? (apo==null ? "应用到系统需安装 Equalizer APO。当前可导出参数。" :
            (apoApplied==null ? "尚未应用。" : "已写入配置 · "+apoApplied+"。")+" 更换耳机请确认型号。端口需在 APO 中注册，独占播放会绕过系统效果。");
        var shownPort=tuneTab==1 ? input : output;
        portButton.Enabled=idle && shownPort!=null;
        portButton.Text=shownPort==null ? (tuneTab==1 ? "没有检测到录音设备" : "没有检测到播放设备") : shownPort.ToString();
        portButton.AccessibleName=(tuneTab==1 ? "录音端口" : "播放端口")+(shownPort==null ? "，无可用端口" : "，当前 "+shownPort+"，点击更换");
        Describe(portButton,portButton.Text);
        Describe(apoStatus,apoStatus.Text);
        pickModel.Enabled=idle && presets!=null;
        pickModel.Text=presets==null ? "载入预设…" : Preset==null ? "选择耳机型号" : Preset.Model;
        pickModel.AccessibleName=Preset==null ? "选择实物型号" : "已选型号 "+Preset.Model+"，点击更换";
        BindTuneLevel();
        eqPlot.Bind(eqPlan); filterList.Visible=eqPlan!=null;
        filterList.Bind(eqPlan==null ? null : eqPlan.Filter);
        if (hadPlan!=(eqPlan!=null) || (tuneTab==2 && tuneCards[2].Visible && applyEq.Visible!=(apo!=null || apoError!=null))) LayoutTuning(tunePage);
        modelStatus.Text=Preset==null ? (suggested.Length==0 ? "型号印在耳罩或包装上，接收器的名称可能与耳机不同。" : "请确认型号 · "+suggested[0].Preset.Model+" · "+suggested[0].Reason) :
            eqPlan==null ? "当前端口采样率不足以应用该预设" : rate+" Hz    余量 "+eqPlan.HeadroomDb.ToString("F1")+" dB    "+eqMatchReason;
    }
    async void MeasureEq()
    {
        if (switching) { TuneMessage("设备切换中，请稍后重试。",true); return; }
        if (tuningJob!=null || ramp!=null || TuneOut==null) return;
        var output=TuneOut; var plan=eqPlan; string id=output.Port.Id;
        var job=new CancellationTokenSource(); tuningJob=job; pendingRoute=null;
        try {
            ReadApoStatus();
            if (apoError!=null || apo==null || plan==null) throw new InvalidOperationException(apoError ?? "请先选择可以应用的预设");
            string applied=apoApplied;
            int level=audio.Level(id), rate=output.Port.MixRate;
            if (audio.Muted(id) || level==0) throw new InvalidOperationException("端口静音或音量为零");
            if (applied!=null && (dryBands==null || dryEndpoint!=id || dryLevel!=level || dryRate!=rate ||
                applied!=plan.Filter.Model+" · "+plan.Strength+"%"))
                throw new InvalidOperationException("请在同一端口、音量和采样率下先测量应用前的参考音");
            RefreshTuneActions(); TuneMessage("正在播放并测量低电平参考音…");
            var reading=await Task.Run(()=>TuningStream.MeasureBands(id,audio.TuningGuard,job.Token));
            job.Token.ThrowIfCancellationRequested(); ReadApoStatus();
            if (apoError!=null || apoApplied!=applied || audio.Level(id)!=level || audio.Muted(id) ||
                TuneOut==null || TuneOut.Port.MixRate!=rate || !Same(TuneOut.Port.Id,id))
                throw new InvalidOperationException("测量期间端口、音量或配置已变化，请重测");
            if (applied==null) {
                dryBands=reading; dryEndpoint=id; dryLevel=level; dryRate=rate;
                TuneMessage("已记录应用前的频带能量。应用 EQ 后可测量同一参考音。");
            } else TuneMessage(dryBands.Compare(reading,plan));
        } catch (OperationCanceledException) { if (!IsDisposed) TuneMessage("已停止"); }
        catch (Exception error) { if (!IsDisposed) TuneMessage(error.Message,true); }
        finally { tuningJob=null; job.Dispose(); if (!IsDisposed) RefreshTuneActions(); }
    }
    void ReadApoStatus()
    {
        apoApplied=null; apoError=null; apoManaged=false;
        try {
            apo=ApoBridge.Detect();
            if (apo!=null && TuneOut!=null) apoApplied=apo.Applied(TuneOut.Port.Id,out apoManaged);
        } catch (Exception error) { apoError=error.Message; }
    }
    void ChangeEq(bool apply)
    {
        var output=TuneOut;
        if (output==null || apo==null || (apply && eqPlan==null)) return;
        try {
            apo.Change(output.Port.Id,apply ? eqPlan : null,RequireTuningIdle);
            string result=apply ? eqPlan.Filter.Model+" · "+eqPlan.Strength+"%" : null;
            LocalSettings.Put("EqApplied/"+output.Port.Id,result);
            Activity("EQ",output.Group.Name,apply ? "已写入端口配置 · "+result : "已还原端口配置","tuned");
            TuneMessage(apply ? "已将预设写入 Equalizer APO" : "已还原 EQ 配置");
        } finally { ReadApoStatus(); }
    }
    void RestoreTuned(TuneEndpoint port)
    {
        if (port==null) return;
        RequireTuningIdle(); StopLanding(); learnPort=null;
        var tx=levels.Saved(port.Port.Id);
        if (tx!=null && levels.Restore(port.Port.Id,tx.Owner)) { diagnosis=null; TuneMessage("已还原 "+port.Group.Name+" 的音量"); }
    }
    void RequireTuningIdle()
    {
        if (switching) throw new InvalidOperationException("请等设备切换完成。");
        string reason=audio.TuningGuard();
        if (reason!=null) throw new InvalidOperationException(reason);
    }
    void ApplyMicFix()
    {
        var p=TuneIn; RequireTuningIdle();
        if (p==null || diagnosis==null || p.Port.Id!=diagnosedPort || audio.Level(p.Port.Id)!=diagnosedLevel || audio.Muted(p.Port.Id))
            throw new InvalidOperationException("输入或音量已变化，请重新检查");
        int target=MicAdvisor.Target(diagnosis,diagnosedLevel,DeviceGain(p.Port.Id));
        if (target==diagnosedLevel) throw new InvalidOperationException("已到音量边界，请调整话筒距离后重测");
        string owner=Guid.NewGuid().ToString("N");
        try { levels.Begin(p.Port.Id,owner,target,diagnosedLevel); } catch { RollbackLevel(p.Port.Id,owner); throw; }
        diagnosis=null; TuneMessage("输入音量已调整至 "+target+"%，可重新检查或还原");
        Activity("麦克风医生",p.Group.Name,"按诊断调整输入音量","tuned");
    }
    void CancelTuningJob() { if (tuningJob!=null) tuningJob.Cancel(); }
    async void StartTuningJob(bool mic,bool filtered)
    {
        if (switching) { TuneMessage("设备切换中，请稍后重试。",true); return; }
        if (tuningJob!=null) return;
        if (tuneWriter.Busy || tuneLevel.Dragging) { TuneMessage("请等音量调整完成后再试。",true); return; }
        var job=new CancellationTokenSource(); tuningJob=job; pendingRoute=null;
        try {
            var port=mic ? TuneIn : TuneOut;
            if (port==null) throw new InvalidOperationException("请先选择端口");
            string id=port.Port.Id;
            if (audio.Muted(id)) throw new InvalidOperationException("端口处于静音状态，请先检查静音设置");
            if (ramp!=null) throw new InvalidOperationException("请等淡入结束后再开始");
            RefreshTuneActions();
            if (mic) {
                diagnosis=null; diagnosedLevel=audio.Level(id); string playback=audio.Default(0,1);
                TuneMessage("请保持安静，正在检查输入…");
                IProgress<int> progress=new Progress<int>(n=>{
                    if (tuningJob==job && !job.IsCancellationRequested && !IsDisposed)
                        TuneMessage(n<30 ? "请保持安静…" : "请以平常音量说话… "+n+"%");
                });
                var report=await Task.Run(()=>TuningStream.Diagnose(id,playback,audio.TuningGuard,progress.Report,job.Token));
                job.Token.ThrowIfCancellationRequested();
                diagnosedPort=id; diagnosis=report; TuneMessage("检查完成");
            } else {
                var preset=eqPlan==null ? null : eqPlan.Filter;
                bool reference=tuneTab==0;
                if (!reference && preset==null) throw new InvalidOperationException("请先选择测量预设");
                TuneMessage(reference ? "正在播放 2 秒参考音" : filtered ? "正在试听 B · 推荐 EQ" : "正在试听 A · 原声");
                await Task.Run(()=>TuningStream.Audition(id,reference ? EqPreset.Reference() : preset.Preview(filtered),audio.TuningGuard,job.Token));
                job.Token.ThrowIfCancellationRequested(); TuneMessage("试听结束");
            }
        } catch (OperationCanceledException) { if (!IsDisposed) TuneMessage("已停止"); }
        catch (Exception e) { if (!IsDisposed) TuneMessage("未完成 · "+e.Message,true); }
        finally { tuningJob=null; job.Dispose(); if (!IsDisposed) { quietUntil=clock.ElapsedMilliseconds+30000; RefreshTuneActions(); } }
    }
    void ChoosePort()
    {
        var box=tuneTab==1 ? inputBox : outputBox;
        var items=box.Items.Cast<TuneEndpoint>().ToList();
        if (items.Count==0) return;
        // The hidden box keeps the selection, so its change handlers still cancel jobs and refresh the page.
        ThemedMenu.Choose(portButton,items.Select(p=>p.ToString()).ToList(),box.SelectedIndex,n=>box.SelectedIndex=n);
    }
    void ChooseModel()
    {
        var candidates=suggested.Select(c=>c.Preset).Distinct().ToArray();
        var ordered=candidates.Concat(presets.Except(candidates)).ToArray();
        using (var picker=new ModelPicker(ordered,Preset,this)) {
            if (picker.ShowDialog(this)!=DialogResult.OK) return;
            CancelTuningJob();
            // The hidden box still owns the selection, so saving and matching run through its handler.
            if (TuneOut!=null) LocalSettings.Put("EqModel/"+TuneOut.Group.Key+"/"+TuneOut.Port.Id,picker.Cleared ? "-" : picker.Picked.Model);
            modelBox.SelectedIndex=picker.Cleared || picker.Picked==null ? 0 : Array.IndexOf(presets,picker.Picked)+1;
        }
    }
    void ExportPreset()
    {
        if (eqPlan==null) return;
        using (var dialog=new SaveFileDialog { Filter="Equalizer APO 参数|*.txt",FileName=Preset.Model+" ParametricEQ.txt" })
            if (dialog.ShowDialog(this)==DialogResult.OK) { File.WriteAllText(dialog.FileName,eqPlan.Filter.Export()); TuneMessage("已导出预设，可在外部均衡器中加载"); }
    }
}
