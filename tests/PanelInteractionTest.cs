using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

// Exercise the WinForms window procedure and real child HWNDs. Only the
// Core Audio adapter is simulated. No global input, routes or volume writes.
internal sealed partial class AudioPanel
{
    internal sealed class InteractionAudio : ReplayAudio
    {
        public int BusyReads,FailReadAfterWrite,ReadFailures,WriteDelay,ReadDelay,LevelDelay,FailNextLevel,WriteCount;
        public bool AppendDevice,HideDefault,FailMeter;
        public int MeterAttempts,SlowReads,ChangeMicOnRead,MuteWrites;
        public InteractionAudio()
        {
            Roles=new[]{"a","a","chat"}; MicRoles=Three("virtual-mic");
            foreach(string id in new[]{"a","b","chat","game","c","desk","virtual-mic"}) Levels[id]=24;
        }
        static AudioItem Port(string id,string name,int flow)
        {
            return new AudioItem {Id=id,Name=name,Flow=flow,State=1,JackConnected=true};
        }
        public override List<AudioItem> Inactive(int direction,Action incomplete)
        {
            return new List<AudioItem>{new AudioItem { Flow=direction,State=direction==0 ? 2 : 8,Id="disabled-"+direction,
                Name=direction==0 ? "HDMI (Studio monitor)" : "Microphone (Headset)" }};
        }
        public override List<SmartGroup> Scan()
        {
            Interlocked.Increment(ref Scans);
            var desk=new SmartGroup { Name="USB",Key="usb",Kind="USB" };
            var media=new SmartGroup { Name="Sonar",Key="sonar",Kind="虚拟",Virtual=true };
            desk.Outputs.Add(Port("a","Alpha",0));
            if(!HideDefault || Roles[1]!="b") desk.Outputs.Add(Port("b","Beta",0));
            if(AppendDevice) desk.Outputs.Add(Port("c","Studio",0));
            desk.Inputs.Add(Port("desk","USB Mic",1));
            media.Outputs.Add(Port("chat","Sonar - Chat (Sonar Virtual Audio Device)",0));
            media.Outputs.Add(Port("game","Sonar - Gaming (Sonar Virtual Audio Device)",0));
            media.Inputs.Add(Port("virtual-mic","Sonar - Microphone (Sonar Virtual Audio Device)",1));
            return new List<SmartGroup>{desk,media};
        }
        public override void RouteOutputs(string[] targets,string[] expected)
        {
            if (WriteDelay>0) Thread.Sleep(WriteDelay);
            base.RouteOutputs(targets,expected);
            ReadFailures=FailReadAfterWrite; FailReadAfterWrite=0;
        }
        public override string[] Outputs()
        {
            if (BusyReads>0) { Interlocked.Decrement(ref BusyReads); throw new COMException("busy",unchecked((int)0x8001010A)); }
            if (ReadFailures>0) { Interlocked.Decrement(ref ReadFailures); throw new COMException("暂时无法读取"); }
            return base.Outputs();
        }
        public override int Level(string id)
        {
            if(id=="game") throw new NotSupportedException("no volume");
            if(ReadDelay>0) Thread.Sleep(ReadDelay);
            return base.Level(id);
        }
        public override bool Muted(string id)
        {
            if(id=="game") throw new COMException("no mute");
            if(id=="desk" && Interlocked.Exchange(ref ChangeMicOnRead,0)==1) {
                Thread.Sleep(350);
                MicRoles=Three("virtual-mic");
            }
            return base.Muted(id);
        }
        public override void SetMuted(string id,bool enabled)
        {
            Interlocked.Increment(ref MuteWrites);
            base.SetMuted(id,enabled);
        }
        public override void SetLevel(string id,int value)
        {
            Interlocked.Increment(ref WriteCount);
            if(LevelDelay>0) Thread.Sleep(LevelDelay);
            if(Interlocked.Exchange(ref FailNextLevel,0)==1) throw new COMException("older write failed");
            base.SetLevel(id,value);
        }
        public override float Meter(AudioCore.PeakMeter meter,string id)
        {
            if(FailMeter) { Interlocked.Increment(ref MeterAttempts); throw new NotSupportedException(); }
            if(Interlocked.Exchange(ref SlowReads,0)==1) Thread.Sleep(450);
            return 0f;
        }
    }

    [DllImport("user32.dll",EntryPoint="SendMessageW")]
    static extern IntPtr TargetControl(IntPtr hwnd,int message,IntPtr w,IntPtr l);
    internal static void MouseAt(Control c,int msg,double fraction=.5)
    {
        int x=(int)(fraction*c.Width),y=c.Height/2;
        TargetControl(c.Handle,msg,new IntPtr(msg==0x201 || msg==0x200 ? 1 : msg==0x204 ? 2 : 0),new IntPtr(x+(y<<16)));
    }
    internal static void Tap(Control c)
    {
        MouseAt(c,0x201); MouseAt(c,0x202);
    }
    static void CheckPanel(bool success,string message)
    {
        if(!success) throw new Exception("Panel interaction: "+message);
    }
    internal PortButton ButtonAt(int flow,string id)
    {
        return lists[flow].Controls.OfType<PortButton>().Single(c=>c.Row.Port.Id==id);
    }
    internal void Settled()
    {
        PumpScanner();
        WaitFor(()=>!switching && !gate.Pending && !gate.Running);
    }
    // Explicit mode only: move our synthetic window, never any other
    // application. The audio adapter and every volume write are simulated.
    internal void SmokeDisplays(string folder)
    {
        var backend=(InteractionAudio)audio;
        preferNew=false; tuneEnabled=false;
        Open(); WaitFor(()=>hasSnapshot && !readingLevels); Settled();
        var displays=Screen.AllScreens.OrderByDescending(s=>s.Primary).ToArray();
        var first=new Dictionary<string,System.Drawing.Size>();
        int count=0;
        foreach(var display in Enumerable.Range(0,3).SelectMany(i=>displays)) {
            var area=display.WorkingArea;
            Location=new System.Drawing.Point(area.Left+Math.Max(0,(area.Width-Width)/2),area.Top+Math.Max(0,(area.Height-Height)/2));
            long since=clock.ElapsedMilliseconds;
            WaitFor(()=>clock.ElapsedMilliseconds-since>=220);
            float scale=DpiWindow.ScaleAt(display);
            Console.WriteLine("Monitor {0}, expected={1:F2} actual={2:F2} window={3} client={4} font={5}px",
                display.DeviceName,scale,UiScale,Bounds,ClientSize,Theme.Face(this,10.5f).Size);
            CheckPanel(Math.Abs(scale-UiScale)<.001f && Screen.FromControl(this).DeviceName==display.DeviceName,
                "layout did not follow destination display");
            System.Drawing.Size seen;
            if (first.TryGetValue(display.DeviceName,out seen))
                CheckPanel(Math.Abs(seen.Width-ClientSize.Width)<=2 && Math.Abs(seen.Height-ClientSize.Height)<=2,
                    "apparent size drift after repeated monitor changes");
            else first.Add(display.DeviceName,ClientSize);
            CheckPanel(lists[1].Bottom<=communication.Top && communication.Bottom<=summary.Top &&
                !lists.Any(c=>c.HorizontalScroll.Visible) && rail.Right<=findButton.Left && volume[0].Right<=lane[0].Width,
                "monitor transition damaged layout");
            string next=backend.Roles[1]=="a" ? "b" : "a";
            Tap(ButtonAt(0,next)); Settled(); WaitFor(()=>!readingLevels);
            CheckPanel(backend.Roles[1]==next && ButtonAt(0,next).Selected && backend.Roles[2]=="chat","display pick mismatch");
            MouseAt(volume[0],0x201,.25); MouseAt(volume[0],0x202,.7);
            WaitFor(()=>!writers[0].Busy);
            CheckPanel(Math.Abs(backend.Levels[next]-70)<=2,"display fader coordinate");
            if (count<displays.Length) {
                using(var image=new System.Drawing.Bitmap(Width,Height)) {
                    DrawToBitmap(image,new System.Drawing.Rectangle(0,0,Width,Height));
                    image.Save(System.IO.Path.Combine(folder,"display-"+count+".png"));
                }
                ShowQuick(); WaitFor(()=>quick!=null && quick.Visible);
                CheckPanel(Math.Abs(quick.UiScale-DpiWindow.ScaleAt(Screen.FromPoint(Cursor.Position)))<.001f &&
                    Math.Abs(UiScale-scale)<.001f,"independent flyout DPI affected the main window");
                var tabs=quick.Controls.OfType<NavRail>().Single();
                foreach(var target in new[]{Screen.FromPoint(Cursor.Position)}.Concat(displays).Concat(new[]{Screen.FromPoint(Cursor.Position)})) {
                    var work=target.WorkingArea;
                    quick.Location=new System.Drawing.Point(work.Left+(work.Width-quick.Width)/2,work.Top+(work.Height-quick.Height)/2);
                    long movedAt=clock.ElapsedMilliseconds;
                    WaitFor(()=>clock.ElapsedMilliseconds-movedAt>=100);
                    Console.WriteLine("Flyout target={0} seen={1} scale={2}",target.DeviceName,Screen.FromControl(quick).DeviceName,quick.UiScale);
                    CheckPanel(Math.Abs(quick.UiScale-DpiWindow.ScaleAt(target))<.001f,"flyout did not follow display");
                    for(int flow=0;flow<=1;flow++) {
                        tabs.Index=flow;
                        var list=quick.Controls.OfType<DeviceList>().Single(c=>c.Visible);
                        int row=Theme.Px(quick,37),margin=Theme.Px(quick,36)+Theme.Px(quick,2);
                        var picks=list.Controls.OfType<PortButton>().OrderBy(c=>c.Top).ToArray();
                        Console.WriteLine("Flyout {0}, direction {1}, width={2} list={3} row={4}, expected={5}x{6}",
                            target.DeviceName,flow,quick.Width,list.Size,picks.First().Bounds,list.Width-margin,row);
                        CheckPanel(picks.Length==list.Count && list.RowHeight==row && picks.All(p=>p.Height==row &&
                            p.Width==list.Width-margin) && picks.Last().Bottom==list.Height,"flyout row hit area drift");
                        CheckPanel(tabs.Controls.Cast<Control>().All(t=>t.Height==tabs.Height) &&
                            quick.Bottom<=work.Bottom && quick.Right<=work.Right && Screen.FromControl(quick).DeviceName==target.DeviceName,
                            "flyout tab sizes or tray anchoring");
                    }
                }
                quick.Close();
            }
            count++;
        }
        if (displays.Length>1) {
            foreach (var dialog in new[]{"查找设备","输出设备","切换记录"}) {
                int step=0;
                Exception error=null;
                using(var move=new System.Windows.Forms.Timer{Interval=220}) {
                    move.Tick+=delegate {
                        var win=Application.OpenForms.Cast<Form>().FirstOrDefault(w=>w.Text==dialog) as DpiWindow;
                        if (win==null) { if (++step>12) throw new Exception("Dialog not visible "+dialog); return; }
                        try {
                            if (step>0) {
                                var display=displays[(step-1)%displays.Length];
                                CheckPanel(Math.Abs(win.UiScale-DpiWindow.ScaleAt(display))<.001f,
                                    "dialog scale mismatch "+dialog);
                                CheckPanel(win.Controls.OfType<PillButton>().All(c=>c.Right<=win.ClientSize.Width+1 &&
                                    c.Bottom<=win.ClientSize.Height+1),"clipped modal controls "+dialog);
                                foreach (var list in win.Controls.OfType<DetailTable>())
                                    CheckPanel(list.Columns.Cast<ColumnHeader>().Sum(c=>c.Width)<=list.Width,
                                        "clipped table after cross-screen move "+dialog);
                                if (step<=displays.Length) using (var bmp=new System.Drawing.Bitmap(win.Width,win.Height)) {
                                    win.DrawToBitmap(bmp,new System.Drawing.Rectangle(0,0,win.Width,win.Height));
                                    bmp.Save(System.IO.Path.Combine(folder,dialog+"-"+step+".png"));
                                }
                            }
                            if (step>=2*displays.Length) { move.Stop(); win.Close(); return; }
                            var area=displays[step%displays.Length].WorkingArea;
                            step++;
                            win.Location=new System.Drawing.Point(area.Left+Math.Max(0,(area.Width-win.Width)/2),
                                area.Top+Math.Max(0,(area.Height-win.Height)/2));
                        } catch(Exception e) { error=e; move.Stop(); win.Close(); }
                    };
                    move.Start();
                    if (dialog=="查找设备") FindMissingDevices();
                    else if (dialog=="输出设备") InspectPort(ButtonAt(0,"a").Row);
                    else ShowDecisions();
                }
                if (error!=null) throw error;
                CheckPanel(step==2*displays.Length,"modal monitor count");
                Console.WriteLine("Verified {0} monitor placements for {1}.",step,dialog);
            }
        }
        Console.WriteLine("Verified {0} displays and {1} window placements with synthetic input and independent flyout scale.",displays.Length,count);
    }

    internal void SmokeInteraction()
    {
        var d=(InteractionAudio)audio;
        tuneEnabled=false; preferNew=false;
        Open(); WaitFor(()=>hasSnapshot && !readingLevels); Settled();
        CheckPanel(lists[0].Count==4 && lists[1].Count==2 && ButtonAt(1,"virtual-mic").Selected,"virtual microphone hidden");
        var alpha=ButtonAt(0,"a");
        var beta=ButtonAt(0,"b");
        var chat=ButtonAt(0,"chat");
        MouseAt(beta,0x201); MouseAt(beta,0x202,1.1);
        CheckPanel(!switching && d.Writes==0,"release outside changed devices");
        // With a disclosure open, an ignored right click would otherwise hang.
        using(var close=new System.Windows.Forms.Timer{Interval=65}) {
            bool opened=false;
            close.Tick+=delegate {
                var dialog=Application.OpenForms.Cast<Form>().FirstOrDefault(f=>f.Text=="输出设备");
                if(dialog==null) return;
                opened=true; dialog.Close();
            };
            close.Start(); MouseAt(beta,0x204); MouseAt(beta,0x205); close.Stop();
            CheckPanel(opened && !switching && d.Writes==0,"right-click must inspect only");
        }
        MouseAt(beta,0x201);
        d.AppendDevice=true; bus.Publish(ScanReason.Refresh); Settled();
        CheckPanel(beta==ButtonAt(0,"b"),"stable endpoint handle was replaced");
        MouseAt(beta,0x202); Settled();
        CheckPanel(d.Roles.SequenceEqual(new[]{"b","b","chat"}) && beta.Selected,"click interrupted by unrelated insertion");
        d.FailReadAfterWrite=4;
        Tap(chat); WaitFor(()=>d.Roles[1]=="chat");
        Tap(alpha); Settled();
        CheckPanel(d.Roles.SequenceEqual(new[]{"a","a","chat"}) && fixedCalls[0]=="chat",
            "lost the dedicated call device when a second click preceded delayed verification");
        d.BusyReads=1; int beforeRetry=d.Writes;
        Tap(beta); Settled();
        CheckPanel(beta.Selected && d.Writes==beforeRetry+1 && d.BusyReads==0,"busy first role read cancelled or repeated a write");
        d.FailReadAfterWrite=4; d.HideDefault=true;
        Tap(alpha); Settled();
        d.FailReadAfterWrite=4;
        Tap(beta); WaitFor(()=>incomplete && !switching);
        CheckPanel(awaitingReadback[0]==null && defaultOut=="b" && awaitingStay==null,
            "independent readback was blocked by partial inventory or trained a partial choice");
        d.HideDefault=false; bus.Publish(ScanReason.Refresh); Settled();
        beta=ButtonAt(0,"b"); // the disappeared device now has a new HWND
        Tap(chat); Settled(); Tap(alpha); Settled();
        CheckPanel(d.Roles.SequenceEqual(new[]{"a","a","chat"}) && fixedCalls[0]=="chat","dedicated call device lost on round trip");
        RequestSwitch(alpha.Row.Port,RouteScope.Follow); Settled();
        Tap(beta); Settled();
        CheckPanel(d.Roles.All(s=>s=="b") && FollowsDefault(0,d.Roles),"follow default did not follow");
        RequestSwitch(beta.Row.Port,RouteScope.Calls); Settled(); Tap(alpha); Settled();
        CheckPanel(d.Roles.SequenceEqual(new[]{"a","a","b"}),"pinning current default was ignored");
        RequestSwitch(chat.Row.Port,RouteScope.Calls); Settled();
        Tap(ButtonAt(1,"desk")); Settled();
        CheckPanel(d.MicRoles.All(s=>s=="desk") && d.Roles.SequenceEqual(new[]{"a","a","chat"}),"input change leaked into playback");
        Console.WriteLine("Mouse capture, right-click details, refresh, independent calls, follow, explicit pin and input isolation passed.");
        WaitFor(()=>!readingLevels && mute[1].Enabled);
        // Another program can mute the mic before the next read. A visible
        // Mute button must never become an Unmute command on the worker.
        CheckPanel(!mute[1].On,"stale mute setup");
        d.SetMuted("desk",true);
        Tap(mute[1]); WaitFor(()=>!readingLevels && mute[1].Enabled);
        CheckPanel(d.Muted("desk") && mute[1].On,"Mute on a stale display opened the microphone");
        Tap(mute[1]); WaitFor(()=>!readingLevels && mute[1].Enabled);
        CheckPanel(!d.Muted("desk") && !mute[1].On,"explicit unmute did not apply");
        MouseAt(mute[1],0x201);
        d.SetMuted("desk",true); RefreshLevels();
        WaitFor(()=>!readingLevels && mute[1].On);
        MouseAt(mute[1],0x202);
        CheckPanel(!writingMute[1] && d.Muted("desk"),"command reversed while button was held");
        d.SetMuted("desk",false); RefreshLevels();
        WaitFor(()=>!readingLevels && mute[1].Enabled && !mute[1].On);
        int muteWrites=d.MuteWrites;
        d.ChangeMicOnRead=1;
        var latency=Stopwatch.StartNew(); Tap(mute[1]);
        CheckPanel(latency.ElapsedMilliseconds<200 && writingMute[1] && !mute[1].Enabled,"mute blocked the UI or allowed a second write");
        WaitFor(()=>!writingMute[1] && defaultIn=="virtual-mic");
        CheckPanel(d.MuteWrites==muteWrites && !d.Muted("desk") && !d.Muted("virtual-mic"),"a slow mute followed a different default");
        Tap(ButtonAt(1,"desk")); Settled();
        Console.WriteLine("Stale mute labels, state change during press, slow read and concurrent default replacement passed.");

        d.WriteDelay=75;
        var watch=Stopwatch.StartNew();
        Tap(beta); Tap(alpha); Tap(chat); Tap(ButtonAt(1,"virtual-mic")); Tap(ButtonAt(0,"game"));
        int turns=0;
        while(switching && watch.ElapsedMilliseconds<4000) { Application.DoEvents(); Thread.Sleep(2); turns++; }
        Settled(); WaitFor(()=>!readingLevels);
        d.WriteDelay=0;
        CheckPanel(turns>=2 && d.Roles.SequenceEqual(new[]{"game","game","chat"}) && d.MicRoles.All(s=>s=="virtual-mic"),
            "rapid output and input intents were lost or UI blocked");
        CheckPanel(!volume[0].Enabled && !mute[0].Enabled && ButtonAt(0,"game").Selected,"missing volume service changed role selection");
        d.FailReadAfterWrite=1;
        Tap(beta); Settled();
        CheckPanel(beta.Selected && defaultOut=="b" && status.Role!=Tone.Bad,"single fresh reader exception looked like failed commit");
        d.FailReadAfterWrite=4;
        Tap(alpha); Settled();
        CheckPanel(alpha.Selected && defaultOut=="a" && awaitingReadback[0]==null &&
            journal.Records().Any(r=>r.Source=="手动" && r.Target=="a"),"failed recheck was not reconciled");
        d.RejectRoute=true; Tap(beta); Settled(); d.RejectRoute=false;
        CheckPanel(!beta.Selected && alpha.Selected && status.Role==Tone.Bad && !switching,"failed commit marked selected");
        d.Roles=new[]{"b","b","chat"}; bus.Publish(ScanReason.Default); Settled();
        CheckPanel(beta.Selected && status.Text.Contains("Windows"),"vendor reverted route without warning");
        Console.WriteLine("Rapid independent intents, {0} UI turns, volume-less profile, readback retries/recovery, failed commit and external reversal passed.",turns);

        d.SlowReads=1;
        var nonblocking=Stopwatch.StartNew();
        for(int i=0;i<32;i++) FeedMeters();
        CheckPanel(nonblocking.ElapsedMilliseconds<200,"peak reader blocked UI");
        d.MeterAttempts=0; d.FailMeter=true;
        WaitFor(()=>d.MeterAttempts>=2);
        for(int i=0;i<32;i++) FeedMeters();
        CheckPanel(d.MeterAttempts==2,"unsupported meter hammered audio service");
        d.FailMeter=false;
        WaitFor(()=>!readingLevels);
        d.Levels["b"]=39; d.ReadDelay=510; RefreshLevels();
        long start=clock.ElapsedMilliseconds;
        WaitFor(()=>volume[0].Value==39 || clock.ElapsedMilliseconds-start>1750);
        d.ReadDelay=0;
        CheckPanel(volume[0].Value==39,"periodic refresh starved slow driver");
        WaitFor(()=>!readingLevels);
        int writes=d.WriteCount;
        d.LevelDelay=100; d.FailNextLevel=1;
        MouseAt(volume[0],0x201,.21);
        WaitFor(()=>d.WriteCount>writes);
        for(int i=0;i<60;i++) MouseAt(volume[0],0x200,.3+i*.008);
        MouseAt(volume[0],0x202,.64);
        int target=volume[0].Value;
        WaitFor(()=>!writers[0].Busy);
        CheckPanel(d.Levels["b"]==target && d.WriteCount-writes<=3,"last fader position discarded after earlier failure");
        d.LevelDelay=0;
        MouseAt(volume[0],0x201,.13);
        d.Roles=new[]{"a","a","chat"};
        MouseAt(volume[0],0x202,.2);
        WaitFor(()=>!writers[0].Busy); Settled();
        CheckPanel(d.Levels["a"]==24 && d.Levels["b"]==target,"fader followed wrong endpoint");
        Tap(beta); Settled();
        ShowQuick();
        WaitFor(()=>quick!=null && !quick.IsDisposed && !readingLevels);
        var trayVolume=quick.Controls.OfType<Surface>().Single(c=>c.Visible).Controls.OfType<FlatSlider>().Single();
        CheckPanel(trayVolume.Enabled,"quick fader not initialized");
        var trayMute=quick.Controls.OfType<Surface>().Single(c=>c.Visible).Controls.OfType<PillButton>().Single();
        d.SetMuted("b",true);
        Tap(trayMute); WaitFor(()=>!readingLevels && trayMute.Enabled);
        CheckPanel(d.Muted("b") && trayMute.On && mute[0].On,"stale tray command unmuted an endpoint");
        Tap(trayMute); WaitFor(()=>!readingLevels && trayMute.Enabled);
        CheckPanel(!d.Muted("b") && !mute[0].On,"tray and main mute controls diverged");
        d.HideDefault=true; bus.Publish(ScanReason.Refresh); Settled();
        CheckPanel(incomplete && quick!=null && !trayVolume.IsDisposed && !trayVolume.Enabled && !volume[0].Enabled,"partial scan kept an orphaned fader enabled");
        d.HideDefault=false;
        WaitFor(()=>!incomplete && trayVolume.Enabled && volume[0].Enabled);
        var trayAlpha=quick.Controls.OfType<DeviceList>().Single(c=>c.Visible).Controls.OfType<PortButton>().Single(c=>c.Row.Port.Id=="a");
        Tap(trayAlpha); Settled();
        CheckPanel(defaultOut=="a" && quick!=null && !quick.IsDisposed && ButtonAt(0,"a").Selected,"quick selection did not update main view");
        quick.Close();
        CheckPanel(!refreshing,"unexpected refresh");
        Tap(refreshButton); Settled();
        CheckPanel(!refreshing && refreshButton.Enabled,"refresh button remained unavailable");
        int beforeWrites=d.Writes,volumeA=d.Levels["a"];
        OpenTuning(beta.Row.Port,0);
        WaitFor(()=>!readingTune);
        CheckPanel(portLabel.Text=="非默认输出" && levelSource.Text=="此设备音量" && referenceButton.Enabled,
            "non-default calibration missing a warning or refused on idle endpoint");
        d.ActiveCall=true; bus.Publish(ScanReason.Poll); Settled();
        CheckPanel(!referenceButton.Enabled && !diagnoseButton.Enabled && tuneFeedback.Text.Contains("通话"),
            "live controls disagreed with active communication guard");
        d.ActiveCall=false; bus.Publish(ScanReason.Poll); Settled();
        CheckPanel(referenceButton.Enabled && diagnoseButton.Enabled,"tuning stayed blocked after a call ended");
        CheckPanel(tuneId=="b" && tuneLevel.Enabled && tuneLevel.Value==d.Levels["b"],"wrong calibration endpoint");
        MouseAt(tuneLevel,0x201,.35); MouseAt(tuneLevel,0x202,.42);
        int wanted=tuneLevel.Value;
        WaitFor(()=>!tuneWriter.Busy);
        CheckPanel(d.Levels["b"]==wanted && wanted!=target && volumeA==d.Levels["a"] && d.Writes==beforeWrites,
            "calibration moved the default route or an unrelated fader");
        Tap(tuneMute); WaitFor(()=>!writingMute[0] && !readingTune && tuneMute.Enabled);
        CheckPanel(d.Muted("b") && !d.Muted("a") && tuneMute.On,"calibration muted a different port");
        Tap(tuneMute); WaitFor(()=>!writingMute[0] && !readingTune && tuneMute.Enabled);
        SelectTuneTab(1); WaitFor(()=>!readingTune);
        CheckPanel(tuneId=="desk" && portLabel.Text=="非默认输入" && tuneLevel.Enabled && tuneLevel.Value==d.Levels["desk"] &&
            !d.Muted("b") && d.Writes==beforeWrites,"calibration leaked across directions");
        rail.Index=0;
        Console.WriteLine("Independent nondefault calibration volume, mute and mic selection passed.");
        Console.WriteLine("Slow volume, failed intermediate write, final drag value, default change, meter backoff, partial inventory and tray switch passed.");
    }
}
