using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

// Settings page, the update page host, and the small control helpers shared by the pages.
internal sealed partial class AudioPanel
{
    readonly Surface[] block = new Surface[3];
    readonly Caption[] heading = new Caption[3];
    Caption keyOutLabel, keyMicLabel, keyUndoLabel, identifyBody,modeLabel,biasLabel,guardHint,groupHelp,quietHelp;
    Chip keyOut, keyMic, keyUndo;
    ToggleSwitch autoRoute, startup,virtualSwitch;
    PillButton soundApps, soundPanel, restore, decisionsButton;
    Caption sceneStatus, sensitivityLabel, policyNote;
    readonly Timer ratingTimer=new Timer { Interval=280 };
    readonly System.Collections.Generic.Dictionary<string,int> staged=new System.Collections.Generic.Dictionary<string,int>();
    int SliderValue(string key,int fallback,int min,int max)
    {
        int value;
        return staged.TryGetValue(key,out value) ? value : ReadNumber(key,fallback,min,max);
    }
    void StageSlider(string key,int value)
    {
        staged[key]=value;
        ratingTimer.Stop(); ratingTimer.Start();
    }
    void SaveSliders()
    {
        ratingTimer.Stop();
        if (staged.Count==0) return;
        try {
            foreach(var pair in staged) LocalSettings.Put(pair.Key,pair.Value.ToString());
            staged.Clear();
        } catch (Exception error) {
            staged.Clear();
            sensitivity=ReadNumber("RouteSensitivity",50,0,100);
            sensitivitySlider.Set(sensitivity);
            RefreshSmartSettings();
            if (TuneOut!=null) { MatchPreset(); RefreshTuneActions(); }
            Fail("没有保存滑块设置 · "+error.Message);
        }
    }
    FlatSlider sensitivitySlider;
    PillButton autonomyButton, offerButton;
    readonly string[] autonomyLabels = { "按使用习惯决定","仅提醒","先询问","直接切换并提示","静默切换" };

    void RefreshSmartSettings()
    {
        autonomyButton.Enabled=sensitivitySlider.Enabled=virtualSwitch.Enabled=preferNew;
        autonomyButton.Text = autonomyLabels[autonomy + 1];
        sensitivityLabel.Text = sensitivity.ToString();
        offerButton.Enabled = pendingRoute != null && clock.ElapsedMilliseconds < offerUntil;
        offerButton.Visible=offerButton.Enabled;
        offerButton.Text = offerButton.Enabled ? "切到 "+pendingRoute.Evidence.Winner().Name : "";
        Describe(offerButton,offerButton.Text);
        UpdateSummary();
    }

    Caption Cap(Control parent, string text, float pt, bool bold, Tone tone)
    {
        var c = new Caption { Text = text, Pt = pt, Bold = bold, Role = tone };
        parent.Controls.Add(c);
        return c;
    }
    PillButton Pill(Control parent, string text, ButtonLook look, string name, Action fn)
    {
        var b = new PillButton { Text = text, Kind = look, AccessibleName = name };
        b.Click += delegate { Act(fn); };
        parent.Controls.Add(b);
        return b;
    }
    ToggleSwitch Switch(Control parent, string text, bool on, Action<bool> changed)
    {
        var s = new ToggleSwitch { Text = text, AccessibleName = text };
        s.Set(on);
        s.CheckedChanged += delegate { changed(s.Checked); };
        parent.Controls.Add(s);
        return s;
    }

    void BuildSettings(Surface page)
    {
        page.AutoScroll=true; page.Divide=true;
        string[] titles={ "快捷键","自动切换","Windows" };
        for(int i=0;i<block.Length;i++) {
            block[i]=new Surface { Rule=i==2,BackColor=Theme.Surface };
            page.Controls.Add(block[i]);
            heading[i]=Cap(block[i],titles[i],12.5f,true,Tone.Ink);
        }
        keyOutLabel=Cap(block[0],"轮换常用输出",10f,false,Tone.Ink);
        keyMicLabel=Cap(block[0],"麦克风静音或取消静音",10f,false,Tone.Ink);
        keyUndoLabel=Cap(block[0],"撤销上次自动切换",10f,false,Tone.Ink);
        keyOut=new Chip(); keyMic=new Chip(); keyUndo=new Chip();
        block[0].Controls.AddRange(new Control[]{keyOut,keyMic,keyUndo});
        groupHelp=Cap(block[0],"点设备名右侧的“…”设置用途。排除轮换后，仍可手动切换。",9.5f,false,Tone.Muted);
        groupHelp.Wrap=true;
        autoRoute=Switch(block[1],"按设备接入和使用场景选择输出",preferNew,on=>{
            try { LocalSettings.Put("PreferNewOutput",on ? "1":"0"); preferNew=on; pendingRoute=null; RefreshSmartSettings(); }
            catch(Exception e) { autoRoute.Set(preferNew); Fail(e.Message); }
        });
        modeLabel=Cap(block[1],"切换方式",10f,false,Tone.Ink);
        autonomyButton=Pill(block[1],"",ButtonLook.Menu,"选择自动切换方式",delegate {
            ThemedMenu.Choose(autonomyButton,autonomyLabels,autonomy+1,n=>Act(delegate {
                LocalSettings.Put("RouteAutonomy",(n-1).ToString()); autonomy=n-1; pendingRoute=null; RefreshSmartSettings();
            },false));
        });
        biasLabel=Cap(block[1],"切换灵敏度",10f,false,Tone.Ink);
        sensitivityLabel=Cap(block[1],"",11f,false,Tone.Ink); sensitivityLabel.Numeric=true;
        sensitivityLabel.Align=ContentAlignment.MiddleRight;
        sensitivitySlider=new FlatSlider { AccessibleName="切换灵敏度" };
        sensitivitySlider.Set(sensitivity);
        sensitivitySlider.ValueChanged+=delegate {
            sensitivity=sensitivitySlider.Value;
            StageSlider("RouteSensitivity",sensitivity);
            pendingRoute=null; RefreshSmartSettings();
        };
        sensitivitySlider.MouseUp+=delegate { SaveSliders(); };
        block[1].Controls.Add(sensitivitySlider);
        quietHelp=Cap(block[1],"值越低，越倾向保留当前输出。手动选好后，30 秒内不再自动切换。",9.5f,false,Tone.Muted);
        quietHelp.Wrap=true;
        virtualSwitch=Switch(block[1],"虚拟线路占用时也可询问我",virtualOffers,on=>{
            try {
                LocalSettings.Put("VirtualOffers",on ? "1" : "0"); virtualOffers=on; pendingRoute=null;
                RefreshSmartSettings();
            } catch(Exception error) { virtualSwitch.Set(virtualOffers); Fail(error.Message); }
        });
        guardHint=Cap(block[1],"仅限 Windows 音频服务使用非默认虚拟输入时。确认后只切输出，保留麦克风和音量。",9.5f,false,Tone.Muted);
        guardHint.Wrap=true;
        sceneStatus=Cap(block[1],"",10f,true,Tone.Ink);
        policyNote=Cap(block[1],"",9.5f,false,Tone.Muted);
        offerButton=Pill(block[1],"",ButtonLook.Solid,"接受切换建议",AcceptOffer);
        decisionsButton=Pill(block[1],"详情",ButtonLook.Link,"查看自动切换详情",ShowBasis);
        decisionsButton.Symbol=Mark.Info;
        startup=Switch(block[2],"登录后在托盘运行",LocalSettings.Startup,on=>{
            try { LocalSettings.Startup=on; }
            catch(Exception e) { startup.Set(!on); Fail(e.Message); }
        });
        identifyBody=Cap(block[2],"应用仍从原来的设备出声时，到音量混合器检查它有没有单独指定输出。",9.5f,false,Tone.Muted);
        identifyBody.Wrap=true;
        soundApps=Pill(block[2],"音量混合器",ButtonLook.Soft,"打开 Windows 音量混合器",()=>Process.Start("ms-settings:apps-volume"));
        soundApps.Symbol=Mark.Mixer;
        soundPanel=Pill(block[2],"声音设置",ButtonLook.Ghost,"打开 Windows 声音设置",()=>Process.Start("ms-settings:sound"));
        soundPanel.Symbol=Mark.Speaker;
        if (!String.IsNullOrEmpty(LocalSettings.Get("BeforeInput")))
            restore=Pill(block[2],"恢复安装前的输入并退出…",ButtonLook.Link,"恢复安装前的输入并退出",Restore);
        RefreshSmartSettings();
    }

    void UpdateShortcuts()
    {
        keyOut.Text="Ctrl + Alt + F8"+(hotOut ? "" : "  被占用");
        keyOut.Role=hotOut ? Tone.Ink : Tone.Warn;
        keyMic.Text="Ctrl + Alt + F7"+(hotMic ? "" : "  被占用");
        keyMic.Role=hotMic ? Tone.Ink : Tone.Warn;
        keyUndo.Text=undoKey==Keys.None ? "从切换记录撤销" : UndoShortcut;
        keyUndo.Role=undoKey==Keys.None ? Tone.Warn : Tone.Ink;
        Describe(keyUndo,undoKey==Keys.F6 ? "Ctrl + Alt + F9 已被占用，改用 Ctrl + Alt + F6。" : null);
        hint=hotOut && hotMic && undoKey!=Keys.None ?
            "Ctrl + Alt + F8  轮换常用输出      Ctrl + Alt + F7  麦克风静音      Ctrl + Alt + "+undoKey+" 撤销自动切换" :
            "部分快捷键无法注册，请在设置中查看。";
    }

    void LayoutSettings(Control page)
    {
        bool small=page.Height<P(560);
        int pad=P(small ? 22 : 28),mid=page.ClientSize.Width/2;
        int w=mid-2*pad,top=P(small ? 10 : 21);
        int ry=P(small ? 203 : 257),row=P(small ? 34 : 42);
        var scroll=((Panel)page).AutoScrollPosition;
        block[1].SetBounds(pad,top+scroll.Y,w,P(small ? 435 : 530));
        block[0].SetBounds(mid+pad,top+scroll.Y,w,ry-top);
        block[2].SetBounds(mid+pad,ry+scroll.Y,w,P(small ? 243 : 292));
        for(int i=0;i<3;i++) heading[i].SetBounds(0,i==2 ? P(small ? 9 : 20) : 0,w,P(32));

        var keys=new[]{keyOut,keyMic,keyUndo};
        var names=new[]{keyOutLabel,keyMicLabel,keyUndoLabel};
        int y=P(small ? 34 : 45);
        for(int i=0;i<keys.Length;i++) {
            keys[i].Fit();
            keys[i].Location=new Point(w-keys[i].Width,y+(row-keys[i].Height)/2);
            names[i].SetBounds(0,y,w-keys[i].Width-P(8),row);
            y+=row;
        }
        groupHelp.SetBounds(0,y+P(small ? 2 : 10),w,P(47));
        autoRoute.SetBounds(0,P(small ? 35 : 43),w,P(36));
        y=P(small ? 81 : 99);
        modeLabel.SetBounds(0,y,P(91),P(36));
        autonomyButton.SetBounds(P(98),y,w-P(98),P(36));
        y+=P(small ? 49 : 61);
        biasLabel.SetBounds(0,y,P(91),P(35));
        sensitivitySlider.SetBounds(P(88),y,w-P(127),P(35));
        sensitivityLabel.SetBounds(w-P(38),y,P(38),P(35));
        quietHelp.SetBounds(0,y+P(36),w,P(46));
        y+=P(small ? 92 : 110);
        virtualSwitch.SetBounds(0,y,w,P(34));
        guardHint.SetBounds(0,y+P(36),w,P(51));
        y+=P(small ? 98 : 122);
        sceneStatus.SetBounds(0,y,w-P(81),P(30));
        decisionsButton.SetBounds(w-P(78),y,P(78),P(30));
        policyNote.SetBounds(0,y+P(29),w,P(27));
        offerButton.SetBounds(0,y+P(60),w,P(34));

        y=heading[2].Bottom+P(small ? 5 : 12);
        startup.SetBounds(0,y,w,P(34));
        y+=P(small ? 38 : 53);
        identifyBody.SetBounds(0,y,w,P(49));
        y+=P(small ? 54 : 61);
        int half=(w-P(12))/2;
        soundApps.SetBounds(0,y,half,P(35));
        soundPanel.SetBounds(w-half,y,half,P(35));
        if(restore!=null) restore.SetBounds(0,y+P(42),w,P(32));
    }

    void BuildUpdates(Control page)
    {
        updates = new UpdatePage(this, tag =>
        {
            rail.Badge(UpdatePageIndex, true);
            tray.ShowBalloonTip(5000, "桌面音频有新版本", tag + " 已发布，可在更新页安装并重启。", ToolTipIcon.Info);
        }, delegate { closing = true; Close(); });
        updates.Dock = DockStyle.Fill;
        page.Controls.Add(updates);
    }
}
