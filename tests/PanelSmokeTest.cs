using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

internal sealed partial class AudioPanel
{
    internal sealed class ReadOnlyAudio : PanelAudio
    {
        public override void SetLevel(string id,int value) { throw new Exception("Read-only volume"); }
        public override void SetMuted(string id,bool value) { throw new Exception("Read-only mute"); }
        public override void RouteOutputs(string[] target,string[] expected) { throw new Exception("Read-only output"); }
        public override void RouteInputs(string[] target,string[] expected) { throw new Exception("Read-only input"); }
    }
    internal class ReplayAudio : PanelAudio
    {
        public volatile bool Connected, ActiveCall, Bluetooth, HfpOnly;
        public bool VirtualMonitor;
        public string Foreground;
        public readonly Dictionary<string,int> Levels=new Dictionary<string,int>{{"old-music",55},{"usb",88},{"desk",50},{"hf",22},{"hfin",25}};
        public int LevelAtRoute;
        public float Signal;
        public bool RejectRoute;
        public Action AfterLevelWrite, OnNextGuard;
        public override int Level(string id) { return Levels[id]; }
        public override void SetLevel(string id,int value)
        {
            Levels[id]=value;
            var changed=AfterLevelWrite; AfterLevelWrite=null;
            if (changed!=null) changed();
        }
        public override GainPoint[] GainPoints(string id) { return new[]{new GainPoint(0,-100),new GainPoint(Level(id),Level(id)-100),new GainPoint(100,0)}; }
        readonly HashSet<string> muted=new HashSet<string>();
        public override bool Muted(string id) { lock (muted) return muted.Contains(id); }
        public override void SetMuted(string id,bool value) { lock (muted) { if (value) muted.Add(id); else muted.Remove(id); } }
        public override float Meter(AudioCore.PeakMeter meter,string id) { return Signal; }
        public override float Peak(string id) { return Signal; }
        public override string TuningGuard() { return ActiveCall ? "会议保护" : null; }
        public readonly Stopwatch Clock = Stopwatch.StartNew();
        public int Scans, Writes;
        public int SlowCycleRead;
        public long AppliedAt;
        public string[] Roles = { "old-console", "old-music", "old-call" };
        public string[] MicRoles = { null,null,null };
        public override List<SmartGroup> ScanChanged(string[] changed) { return Scan(); }
        public override List<SmartGroup> Scan()
        {
            Interlocked.Increment(ref Scans);
            var result = new List<SmartGroup> { Group("old-music","音箱") };
            if (Bluetooth)
            {
                result[0].Inputs.Add(new AudioItem { Id="desk",Name="桌面话筒", Flow=1 });
                result[0].Forms["desk"] = 4;
            }
            if (Connected) result.Add(Group("usb","USB 耳机"));
            if (Bluetooth && Connected)
            {
                var bt = result[1];
                bt.Kind="Bluetooth"; bt.Outputs[0].Name="Stereo"; bt.Forms["usb"]=3; bt.Outputs[0].Channels=2;
                bt.Outputs.Add(new AudioItem { Id="hf",Name="Hands-Free AG Audio" });
                if (HfpOnly) bt.Outputs.RemoveAt(0);
                bt.Inputs.Add(new AudioItem { Id="hfin",Name="Headset",Flow=1 });
            }
            return result;
        }
        static SmartGroup Group(string id,string name)
        {
            var g = new SmartGroup { Key = id, Name = name, Kind = "USB", Details = "1 路播放" };
            g.Outputs.Add(new AudioItem { Id = id, Name = name, Flow = 0, State = 1, JackConnected=true });
            return g;
        }
        public override string Default(int flow,int role) { return flow == 0 ? Roles[role] : MicRoles[role]; }
        public override string[] Outputs() {
            var snapshot=(string[])Roles.Clone();
            if (Interlocked.Exchange(ref SlowCycleRead,0)==1) Thread.Sleep(380);
            return snapshot;
        }
        public override string[] Inputs() { return (string[])MicRoles.Clone(); }
        public override void RouteInputs(string[] targets,string[] expected)
        {
            RouteTransaction.Apply(targets,i => MicRoles[i],(i,v) => MicRoles[i]=v,expected);
        }
        public override SceneSignals Context(List<SmartGroup> groups,string[] roles,string[] inputRoles=null)
        {
            var s=new SceneSignals { Hour=12,Communicating=ActiveCall,Foreground=Foreground };
            if (VirtualMonitor) s.NoteCapture(true,false,121,121,"Virtual cable");
            return s;
        }
        public override SwitchGuard RouteGuard(string[] roles) {
            var action=OnNextGuard; OnNextGuard=null;
            if (action!=null) action();
            return SwitchGuard.Evaluate(Context(null,roles));
        }
        public override void RouteOutputs(string[] targets,string[] expected)
        {
            if (RejectRoute) throw new InvalidOperationException("simulated route failure");
            int level; if (Levels.TryGetValue(targets[1],out level)) LevelAtRoute=level;
            RouteTransaction.Apply(targets,i => Roles[i],(i,v) => Roles[i]=v,expected);
            Writes++; AppliedAt = Clock.ElapsedMilliseconds;
        }
    }

    void SmokeTray()
    {
        // WinForms enters Opening with Cancel set when the menu initially has no items.
        var menu=tray.ContextMenuStrip;
        var opening=typeof(ToolStripDropDown).GetMethod("OnOpening",BindingFlags.Instance|BindingFlags.NonPublic);
        if (menu.Items.Count!=0) throw new Exception("First-open test requires an empty tray menu");
        Action<int,int,Keys,int> check=(primary,alternate,expected,attempts)=>{
            var keys=new List<Keys>();
            BindShortcuts(Handle,(window,id,key)=>{
                if (id==1 && key==Keys.F8 || id==2 && key==Keys.F7) return 0;
                if (id!=3 || window!=Handle) throw new Exception("Wrong undo command target");
                keys.Add(key);
                return key==Keys.F9 ? primary : alternate;
            });
            UpdateShortcuts();
            if (undoKey!=expected || !keys.SequenceEqual(new[]{Keys.F9,Keys.F6}.Take(attempts)))
                throw new Exception("Unexpected undo registration order");
            var args=new System.ComponentModel.CancelEventArgs(menu.Items.Count==0);
            opening.Invoke(menu,new object[]{args});
            var undo=menu.Items.OfType<ToolStripMenuItem>().Single(item=>item.Text=="撤销最近自动切换");
            if (args.Cancel || menu.Items[0].Text!="打开音频面板" || menu.Items[menu.Items.Count-1].Text!="退出")
                throw new Exception("Tray menu cancelled or incomplete");
            string shortcut=expected==Keys.None ? "" : "Ctrl + Alt + "+expected;
            if (undo.ShortcutKeyDisplayString!=shortcut || (expected==Keys.None ?
                !keyUndo.Text.Contains("切换记录") || hint.Contains("撤销") :
                !keyUndo.Text.StartsWith(shortcut) || !hint.Contains(expected+" 撤销")))
                throw new Exception("Displayed shortcut differs from registration");
        };
        check(1409,0,Keys.F6,2);
        check(1409,1409,Keys.None,2);
        check(5,0,Keys.None,1);
        check(0,0,Keys.F9,1);
        hotOut=hotMic=false; undoKey=Keys.None; UpdateShortcuts();
        Console.WriteLine("First tray menu, rebuild, F9 priority, F6 fallback, double conflict and non-conflict error passed.");
    }

    internal void SmokeReplay(ReplayAudio device)
    {
        WaitFor(() => hasSnapshot);
        SmokeTray();
        PumpScanner();
        WaitFor(() => !gate.Running && !gate.Pending);
        var elapsed = new List<long>();
        preferNew = true; autonomy = 2; tuneEnabled=true;
        for (int i = 0; i < 7; i++)
        {
            // Advance past the quiet period between independent replay runs.
            journal.Clear(); quietUntil = 0;
            int oldScans = device.Scans;
            device.Connected = true;
            long started = device.Clock.ElapsedMilliseconds;
            bus.Publish(ScanReason.Added); bus.Publish(ScanReason.State);
            Open(); // A concurrent view refresh used to consume the new output.
            WaitFor(() => device.Roles[1] == "usb");
            elapsed.Add(device.AppliedAt - started);
            if (device.Scans != oldScans + 1) throw new Exception("burst performed extra scans, run "+i+" count "+(device.Scans-oldScans));
            var record = journal.LatestUndo();

            if (record == null || !record.LatencyMs.HasValue || Math.Abs(record.LatencyMs.Value - elapsed.Last()) > 100 || record.Evidence.SkipReason() != null) throw new Exception("decision replay mismatch");
            SmokeKey(3,i%2==0 ? Keys.F6 : Keys.F9);
            if (!device.Roles.SequenceEqual(new[] { "old-console","old-music","old-call" })) throw new Exception("Hotkey undo failed");
            device.Connected = false;
            bus.Publish(ScanReason.Removed);
            WaitFor(() => groups.Count == 1);
        }
        device.ActiveCall = true; device.Connected = true; quietUntil = 0;
        bus.Publish(ScanReason.Added);
        WaitFor(() => groups.Count == 2);
        if (device.Writes != 14 || journal.Records().Last().Result != "skipped") throw new Exception("call protection failed");
        elapsed.Sort();
        Console.WriteLine("7/7 insertion bursts merged; 7/7 role restores; call guard passed; simulated endpoint -> verified route median {0} ms (range {1}-{2})",
            elapsed[3],elapsed[0],elapsed[6]);
        tuneEnabled=false;
        SmokeAutonomy(device);
        tuneEnabled=false; preferNew=false;
        device.MicRoles=new[]{"desk","desk","desk"};
        SmokeKey(2,Keys.F7);
        if (!device.Muted("desk")) throw new Exception("Default microphone mute");
        SmokeKey(2,Keys.F7);
        if (device.Muted("desk")) throw new Exception("Default microphone unmute");
        device.Levels["usb"]=25;
        if (device.Roles[1]!="old-music") throw new Exception("Unexpected cycle baseline");
        string preservedCall=device.Roles[2];
        SmokeKey(1,Keys.F8);
        if (!device.Roles.SequenceEqual(new[]{"usb","usb",preservedCall})) throw new Exception("Output cycle did not preserve separate call device");
        SmokeKey(1,Keys.F8);
        if (!device.Roles.SequenceEqual(new[]{"old-music","old-music",preservedCall}) || device.MicRoles.Any(r=>r!="desk"))
            throw new Exception("Output cycle wrap or input changed");
        Settled();
        int beforeKeys=device.Writes;
        device.SlowCycleRead=1;
        var keyTime=Stopwatch.StartNew(); Cycle(); Cycle();
        if (keyTime.ElapsedMilliseconds>200 || cycleRead==null || cycleSteps!=2)
            throw new Exception("Rapid F8 keys blocked the window or lost steps");
        WaitFor(()=>cycleRead==null && !switching); Settled();
        if (device.Writes!=beforeKeys || device.Roles[1]!="old-music") throw new Exception("Two F8 presses failed to wrap");
        device.SlowCycleRead=1;
        Cycle();
        var late=cycleRead;
        SetDefault(EndpointView.Find(groups,0,"old-music"));
        WaitFor(()=>late.IsCompleted && cycleRead==null && !switching); Settled();
        if (device.Writes!=beforeKeys || device.Roles[1]!="old-music")
            throw new Exception("Late F8 overrode a newer panel choice");
        Console.WriteLine("Simulated F7 mute/unmute, F8 cycle, wrap, burst, newer click and F6/F9 undo dispatch passed.");
    }

    void SmokePick(AudioItem port)
    {
        SetDefault(port);
        WaitFor(()=>!switching && !gate.Running);
        if (status.Role==Tone.Bad) throw new InvalidOperationException(status.Text);
    }

    void SmokeKey(int id,Keys key)
    {
        var msg=Message.Create(Handle,0x0312,new IntPtr(id),new IntPtr(((int)key<<16)|3));
        WndProc(ref msg);
        if (id==1) WaitFor(()=>!switching && cycleRead==null);
        if (id==2) WaitFor(()=>!writingMute[1]);
    }

    void SmokeAutonomy(ReplayAudio device)
    {
        device.ActiveCall = false;
        bool pinOnArrival=false;
        Action<int> insert = level => {
            // Windows falls back to the independent mic while HFP is absent.
            var originalInputs=device.MicRoles;
            if (device.Bluetooth) device.MicRoles=Three("desk");
            device.Connected = false; bus.Publish(ScanReason.Removed);
            WaitFor(() => groups.Count == 1);
            device.MicRoles=originalInputs;
            if (pinOnArrival) SetCallPin(1,"hfin");
            journal.Clear(); quietUntil = 0; autonomy = level;
            device.Connected = true; bus.Publish(ScanReason.Added);
            WaitFor(() => groups.Count == 2);
        };
        int writes = device.Writes;
        ConfirmHighLevel=text=>{ if (!text.Contains("88%")) throw new Exception("confirmation missing level"); return false; };
        insert(3);
        if (pendingRoute==null || device.Writes!=writes) throw new Exception("high-level automatic route bypassed confirmation");
        AcceptOffer();
        if (journal.LatestUndo()!=null || device.Writes!=writes) throw new Exception("declined offer should not write");
        device.ActiveCall=true;
        SmokePick(groups.Single(g=>g.Key=="usb").Outputs[0]);
        if (device.Writes!=writes || device.Level("usb")!=88) throw new Exception("guarded manual cancel wrote roles or gain");
        ConfirmHighLevel=text=>{ device.Levels["usb"]=91; return true; };
        bool stale=false;
        try { SmokePick(groups.Single(g=>g.Key=="usb").Outputs[0]); } catch (InvalidOperationException) { stale=true; }
        if (!stale || device.Writes!=writes) throw new Exception("stale high-level consent");
        ConfirmHighLevel=text=>true;
        SmokePick(groups.Single(g=>g.Key=="usb").Outputs[0]);
        if (device.LevelAtRoute!=91 || ramp!=null || device.Writes!=writes+1) throw new Exception("confirmed manual route lost the protected gain");
        device.Roles=new[]{"old-console","old-music","old-call"};
        device.ActiveCall=false; device.Levels["usb"]=31; writes=device.Writes;
        device.VirtualMonitor=true;
        insert(3);
        if (device.Writes!=writes || journal.Records().Last().Result!="skipped") throw new Exception("virtual monitor must be observe-only by default");
        virtualOffers=true; insert(3);
        if (device.Writes!=writes || pendingRoute==null || pendingRoute.Evidence.Winner().Level!=1)
            throw new Exception("explicit virtual opt-in cannot authorize automatic writes");
        var inputSnapshot=device.Inputs();
        tuneEnabled=true; AcceptOffer();
        if (!SameRoles(inputSnapshot,device.Inputs()) || device.LevelAtRoute!=31 || ramp!=null || device.Roles[1]!="usb")
            throw new Exception("virtual offer touched gain or microphone");
        UndoRoute("test");
        device.VirtualMonitor=false; virtualOffers=false; tuneEnabled=false;
        writes=device.Writes;
        Console.WriteLine("High volume confirmation, manual cancellation, virtual monitor observation and confirmed output-only switch passed.");
        insert(0);
        if (device.Writes != writes || pendingRoute != null || journal.Records().Last().Result != "hint") throw new Exception("L0 wrote or offered");
        insert(1);
        if (pendingRoute == null || !offerButton.Enabled || device.Writes != writes) throw new Exception("L1 action missing");
        device.ActiveCall = true;
        try { AcceptOffer(); } catch (InvalidOperationException) { }
        if (device.Writes != writes || journal.Records().Last().Result != "skipped") throw new Exception("stale L1 bypassed call protection");
        device.ActiveCall = false; insert(1);
        AcceptOffer();
        if (device.Roles[1] != "usb" || journal.LatestUndo().InputBefore != null) throw new Exception("L1 acceptance");
        UndoRoute("test");
        var previousOverlay = overlay; insert(3);
        if (device.Roles[1] != "usb" || previousOverlay != overlay)
            throw new Exception("L3 notification or missing write");
        var active = journal.LatestUndo();
        device.Roles = new[] { "outside","old-music","old-call" };
        bus.Publish(ScanReason.Default);
        WaitFor(() => defaultOut == "old-music");
        if (journal.LatestUndo() != null || !journal.Records().Any(r => r.Result == "corrected" && r.Related == active.Id))
            throw new Exception("external role correction missing");
        Console.WriteLine("L0 hint, L1 fresh acceptance and stale call veto, L3 silent routing and Windows correction passed.");
        device.Bluetooth = true; device.MicRoles = new[] { "desk","hfin","hfin" }; insert(2);
        var paired = journal.LatestUndo();
        if (paired == null || paired.Target != "usb" || device.MicRoles.Any(p => p != "desk")) throw new Exception("Bluetooth paired route");
        UndoRoute("test");
        if (!device.MicRoles.SequenceEqual(new[] { "desk","hfin","hfin" }) || device.Roles[1] != "old-music")
            throw new Exception("Bluetooth paired undo");
        device.MicRoles=new[]{"hfin","hfin","desk"};
        insert(2);
        if (device.Roles[1]!="usb" || fixedCalls[1]!="desk" || FollowsDefault(1,device.MicRoles))
            throw new Exception("pairing lost the pre-existing dedicated communications mic");
        UndoRoute("test");
        pinOnArrival=true; device.MicRoles=new[]{"desk","hfin","hfin"};
        insert(2);
        if (device.Roles[1]!="old-music" || device.MicRoles[2]!="hfin" || journal.Records().Last().ReasonCode!="bluetooth_pair")
            throw new Exception("paired output replaced a pinned communications mic");
        pinOnArrival=false; SetCallPin(1,null);
        Console.WriteLine("Bluetooth stereo + independent microphone, dedicated call mic and mixed-role undo passed.");
        journal.Clear(); quietUntil = 0; device.Foreground="游戏";
        bus.Publish(ScanReason.Poll);
        WaitFor(() => !gate.Running && !gate.Pending && device.Clock.ElapsedMilliseconds > 16500);
        long observed = clock.ElapsedMilliseconds;
        bus.Publish(ScanReason.Poll);
        WaitFor(() => clock.ElapsedMilliseconds - observed >= 5200);
        bus.Publish(ScanReason.Poll);
        WaitFor(() => device.Roles[1] == "usb");
        if (scenes.Current!="游戏" || journal.LatestUndo().Evidence.Ranked.Any(p => p.Recent))
            throw new Exception("stable scene should switch already-connected devices");
        Console.WriteLine("Stable scene transition reranked connected endpoints without a plug event.");
        UndoRoute("test");
        device.HfpOnly = true; insert(2);
        if (device.Roles[1] == "hf" || journal.LatestUndo() != null) throw new Exception("HFP-only output selected");
        device.HfpOnly = false; bus.Publish(ScanReason.State);
        WaitFor(() => device.Roles[1] == "usb");
        if (!journal.LatestUndo().Evidence.Winner().Recent) throw new Exception("late stereo arrival lost");
        Console.WriteLine("HFP-only connection waited for a later stereo endpoint on the same headset.");
        UndoRoute("test"); device.Levels["usb"]=88; tuneEnabled=true; insert(2);
        if (device.LevelAtRoute>12 || ramp==null) throw new Exception("target must be attenuated before automatic route");
        WaitFor(()=>ramp==null);
        if (device.Level("usb")!=35) throw new Exception("cold headphone ceiling and fade");
        UndoRoute("test"); if (device.Level("usb")!=88) throw new Exception("route undo lost original gain");
        insert(2);
        device.Levels["usb"]=31; WaitFor(()=>ramp==null);
        UndoRoute("test"); if (device.Level("usb")!=31) throw new Exception("ramp overwrote manual edit");
        device.Levels["usb"]=88; insert(2); device.ActiveCall=true;
        int held=device.Level("usb"); WaitFor(()=>ramp==null);
        if (device.Level("usb")!=held) throw new Exception("call did not stop fade");
        device.ActiveCall=false; UndoRoute("test");
        insert(2); device.Signal=1; int start=device.Level("usb"); WaitFor(()=>ramp==null);
        if (device.Level("usb")>=start) throw new Exception("peak suppression");
        device.Signal=0; UndoRoute("test");
        device.RejectRoute=true; insert(2); device.RejectRoute=false;
        if (device.Level("usb")!=88 || device.Roles[1]=="usb") throw new Exception("pre-route volume rollback");
        SmokePick(groups.Single(g=>g.Key=="usb").Outputs.First(p=>p.Id=="usb"));
        WaitFor(()=>ramp==null);
        if (device.Level("usb")!=35 || device.LevelAtRoute>12) throw new Exception("manual route bypassed soft landing");
        rail.Index=TunePageIndex; RefreshTuningPage();
        outputBox.SelectedIndex=outputBox.Items.Cast<TuneEndpoint>().ToList().FindIndex(p=>p.Port.Id=="usb");
        RestoreTuned(TuneOut); if (device.Level("usb")!=88) throw new Exception("manual tuning undo");
        inputBox.SelectedIndex=inputBox.Items.Cast<TuneEndpoint>().ToList().FindIndex(p=>p.Port.Id=="desk");
        diagnosis=new MicReport { Low=true,SpeechDb=-35,NoiseDb=-62,PeakDb=-20 }; diagnosedLevel=50; diagnosedPort="desk";
        ApplyMicFix(); if (device.Level("desk")!=56) throw new Exception("doctor repair");
        RestoreTuned(TuneIn); if (device.Level("desk")!=50) throw new Exception("doctor repair undo");
        var source=groups.First(p=>p.Key=="old-music"); var dest=groups.First(p=>p.Key=="usb");
        for (int n=0;n<3;n++) { levels.Learn(source.Key,65,-35); levels.Learn(dest.Key,30,-70); }
        var plan=LevelPlanner.Plan(55,88,device.GainPoints("old-music"),device.GainPoints("usb"),
            levels.Samples(source.Key),levels.Samples(dest.Key),true,LevelPlanner.Night(DateTime.Now.Hour),DateTime.UtcNow);
        if (plan.Target!=20) throw new Exception("relative gain transfer between two calibrated devices");
        device.Roles=new[]{"old-console","old-music","old-call"};
        device.AfterLevelWrite=delegate { device.OnNextGuard=delegate { device.Levels["usb"]=47; }; };
        int priorWrites=device.Writes;
        insert(2);
        if (device.Writes!=priorWrites || device.Level("usb")!=47 || !journal.Records().Any(r=>r.ReasonCode=="volume_changed"))
            throw new Exception("external level during attenuation must win");
        device.Levels["usb"]=88;
        device.AfterLevelWrite=delegate { device.Roles[2]="external-call"; };
        int beforeWrites=device.Writes;
        insert(2);
        if (device.Writes!=beforeWrites || device.Roles[2]!="external-call" ||
            !journal.Records().Any(r=>r.ReasonCode=="route_changed"))
            throw new Exception("role changed between attenuation and commit");
        Console.WriteLine("P3 pre-route attenuation, manual/automatic fade, peak cut, call/volume interruption, failure rollback, route undo and microphone repair/restore passed.");
    }

    internal void SmokeHardware()
    {
        WaitFor(() => hasSnapshot);
        if (groups.Count == 0) throw new Exception("No Windows endpoints for live check");
        Console.WriteLine("Live audio groups={0}, output={1}, input={2}, callbacks={3}",groups.Count,
            groups.Sum(g => g.Outputs.Count),groups.Sum(g => g.Inputs.Count),events.Registered);
    }
    static void CaptureModal(string folder,string file,string caption,Action open)
    {
        bool found=false;
        var elapsed=Stopwatch.StartNew();
        using (var capture=new System.Windows.Forms.Timer { Interval=140 }) {
            capture.Tick+=delegate {
                var dialog=Application.OpenForms.Cast<Form>().FirstOrDefault(w=>w.Text==caption);
                if (dialog==null) return;
                bool loading=dialog.Controls.OfType<Caption>().Any(c=>c.Text=="正在查找…");
                if (loading && elapsed.ElapsedMilliseconds<4500) return;
                capture.Stop();
                found=!loading && dialog.Controls.OfType<PillButton>().All(c=>c.Bottom<=dialog.ClientSize.Height);
                if (!found && !loading) Console.WriteLine("Clipped button in "+caption);
                using(var bmp=new Bitmap(dialog.Width,dialog.Height)) {
                    dialog.DrawToBitmap(bmp,new Rectangle(0,0,bmp.Width,bmp.Height));
                    bmp.Save(Path.Combine(folder,file+".png"));
                }
                if (file=="inactive") {
                    var grid=dialog.Controls.OfType<DetailTable>().Single();
                    int n=grid.Items.Count;
                    found=found && grid.Items.Cast<ListViewItem>().All(row=>((AudioItem)row.Tag).State!=1);
                    var search=dialog.Controls.OfType<TextBox>().Single();
                    search.Text="no-such-test-device-73519";
                    found=found && grid.Items.Count==0;
                    search.Text="";
                    found=found && grid.Items.Count==n;
                    Console.WriteLine("Inactive inventory: {0} rows; search reset, no selectable live IDs",n);
                }
                dialog.Close();
            };
            capture.Start(); open();
        }
        if (!found) throw new Exception("Modal did not finish loading: "+caption);
    }

    internal void SmokeViews(string folder)
    {
        Open();
        WaitFor(()=>hasSnapshot && !readingLevels && !gate.Running);
        Console.WriteLine("Manual panel {0}/{1}, active rows {2}/{3}, partial={4}, size={5}x{6}",lists[0].Count,lists[1].Count,
            activeName[0].Text,activeName[1].Text,incomplete,ClientSize.Width,ClientSize.Height);
        if (lists[0].Count!=groups.Sum(g=>g.Outputs.Count) || lists[1].Count!=groups.Sum(g=>g.Inputs.Count))
            throw new Exception("Manual panel filtered a Windows endpoint");
        foreach(var tool in new[]{findButton,mixerButton,refreshButton})
            if (Theme.Measure(tool.Text,Theme.Face(this,9.5f))+P(38)>tool.Width)
                throw new Exception("Top toolbar clips "+tool.Text);
        hotOut=hotMic=true; undoKey=Keys.F6; UpdateShortcuts();
        preferNew=true; autoRoute.Set(true); RefreshSmartSettings(); SetStatus(hint,Tone.Muted);
        for (int i = 0; i < 4; i++)
        {
            rail.Index = i; LayoutAll(); Update();
            if (!status.Visible || status.Top<pages[i].Bottom || !historyButton.Visible)
                throw new Exception("Feedback must remain accessible on page "+i);
            if (i==0) WaitFor(()=>!readingLevels);
            if (i == UpdatePageIndex)
            {
                var available = new UpdateResult(UpdateState.Available,"发现新版本 v1.9.0。","v1.9.0") {
                    Package = new UpdatePackage(1,123,new String('a',64),new Version(1,9,0))
                };
                updates.ShowRelease(available);
                if (!updates.Controls.Find("InstallUpdate",true).Any(c => c.Visible && c.Enabled))
                    throw new Exception("In-app update action missing");
            }
            using (var bmp = new Bitmap(Width,Height)) { DrawToBitmap(bmp,new Rectangle(0,0,Width,Height)); bmp.Save(Path.Combine(folder,"page-"+i+".png")); }
        }
        rail.Index=TunePageIndex;
        for (int i=0;i<3;i++) {
            SelectTuneTab(i); WaitFor(()=>!readingTune);
            if (i==0 && (comfortState.Bottom>referenceButton.Top || restoreOutput.Bottom>tuneCards[0].Height ||
                (phoneCap.Visible && (comfortState.Bottom>Math.Min(capLabel.Top,phoneCap.Top) ||
                Math.Max(capLabel.Bottom,phoneCap.Bottom)>referenceButton.Top))))
                throw new Exception("Comfort instructions, headphone ceiling and buttons need separate rows.");
            if (i==2) {
                WaitFor(()=>presets!=null);
                modelBox.SelectedItem=presets.First(p=>p.Model=="Sennheiser HD 600");
                if (tuneCards[2].Top+applyEq.Bottom>tunePage.ClientSize.Height || stopAudio.Bottom>tunePage.ClientSize.Height ||
                    tuneCards[2].Top+apoStatus.Bottom>tunePage.ClientSize.Height || tuneFeedback.Bottom>tunePage.ClientSize.Height)
                    throw new Exception("EQ actions require scrolling");
            }
            Update();
            using (var bmp=new Bitmap(Width,Height)) { DrawToBitmap(bmp,new Rectangle(0,0,Width,Height)); bmp.Save(Path.Combine(folder,"tuning-"+i+".png")); }
        }
        if (eqPlan==null || !eqPlot.Visible || !filterList.Visible || eqPlot.Right>=filterList.Left)
            throw new Exception("Missing EQ response or parameters");
        var fullSize=ClientSize;
        ClientSize=new Size(P(980),P(560));
        LayoutAll(); Update();
        Console.WriteLine("EQ compact: available={0}, feedback bottom={1}, table height={2}",tunePage.ClientSize.Height,tuneFeedback.Bottom,filterList.Height);
        if (applyEq.Bottom+tuneCards[2].Top>tunePage.ClientSize.Height || stopAudio.Bottom>tunePage.ClientSize.Height ||
            tuneFeedback.Bottom>tunePage.ClientSize.Height || filterList.Height<P(64))
            throw new Exception("Compact EQ controls below viewport");
        using (var image=new Bitmap(Width,Height)) {
            DrawToBitmap(image,new Rectangle(0,0,Width,Height)); image.Save(Path.Combine(folder,"compact.png"));
        }
        rail.Index=0; LayoutAll(); Update();
        if (lane[1].Bottom>pages[0].Height || mute[1].Bottom>lane[1].Height || summary.Bottom>pages[0].Height)
            throw new Exception("Compact window clips a device action");
        WaitFor(()=>!readingLevels);
        using(var bmp=new Bitmap(Width,Height)) { DrawToBitmap(bmp,new Rectangle(0,0,Width,Height)); bmp.Save(Path.Combine(folder,"compact-devices.png")); }
        var minimum=MinimumSize;
        MinimumSize=Size.Empty;
        ClientSize=new Size(P(780),P(420)); LayoutAll(); Update();
        foreach (var list in lists) {
            if (list.HorizontalScroll.Visible || list.Controls.Cast<Control>().Any(c=>c.Right>list.ClientSize.Width))
                throw new Exception("Unexpected horizontal scrollbar on device list "+list.Width+" x "+list.Height+
                    " client "+list.ClientSize+" display "+list.DisplayRectangle+" right "+list.Controls.Cast<Control>().Max(c=>c.Right));
        }
        if (lists[1].Bottom>communication.Top || communication.Bottom>summary.Top || summary.Bottom>pages[0].Height ||
            summaryReason.Visible || calls[1].Bottom>communication.Height || rail.Right>findButton.Left)
            throw new Exception("Minimum-height input or call area clipped");
        using (var bmp=new Bitmap(Width,Height)) { DrawToBitmap(bmp,new Rectangle(0,0,Width,Height)); bmp.Save(Path.Combine(folder,"tiny.png")); }
        MinimumSize=minimum; ClientSize=fullSize; LayoutAll();
        CaptureModal(folder,"inactive","查找设备",FindMissingDevices);
        if (ports[0].Count>0) CaptureModal(folder,"details","输出设备",()=>InspectPort(ports[0][0]));
        rail.Index=TunePageIndex; LayoutAll();
        using (var picker = new ModelPicker(presets, presets.First(p => p.Model == "Sony WH-1000XM4")))
        {
            picker.Show(this); Update(); Application.DoEvents();
            using (var bmp = new Bitmap(picker.Width, picker.Height)) { picker.DrawToBitmap(bmp, new Rectangle(0, 0, picker.Width, picker.Height)); bmp.Save(Path.Combine(folder, "picker.png")); }
        }
        using (var capture = new System.Windows.Forms.Timer { Interval = 180 })
        {
            capture.Tick += delegate {
                var dialog = Application.OpenForms.Cast<Form>().FirstOrDefault(w => w.Text == "切换记录");
                if (dialog == null) return;
                capture.Stop();
                using (var bmp = new Bitmap(dialog.Width,dialog.Height)) { dialog.DrawToBitmap(bmp,new Rectangle(0,0,dialog.Width,dialog.Height)); bmp.Save(Path.Combine(folder,"decisions.png")); }
                dialog.Close();
            };
            journal.Add(DecisionRecord.Create("Added","USB 耳机","唯一符合用途的新增输出","applied"));
            capture.Start(); ShowDecisions();
        }
        using (var osd = new RouteOverlay("USB 耳机",53,delegate {}))
        {
            osd.Display();
            using (var bmp = new Bitmap(osd.Width,osd.Height)) { osd.DrawToBitmap(bmp,osd.ClientRectangle); bmp.Save(Path.Combine(folder,"overlay.png")); }
            osd.Close();
        }
        var sample=new SmartGroup { Name="USB",Key="usb",Kind="USB" };
        for(int n=0;n<16;n++) sample.Outputs.Add(new AudioItem { Id="sample"+n,Name="USB "+n,Flow=0 });
        var demo=new[]{EndpointView.Rows(new[]{sample},0),new List<EndpointView>()};
        using (var many=new QuickPanel(demo,new[]{"sample1",null},new[]{"sample2",null},delegate{},delegate{},delegate{},delegate{},delegate{},delegate{})) {
            var scroll=many.Controls.OfType<DeviceList>().First();
            if (!scroll.AutoScroll || scroll.Count!=16 || scroll.Controls.OfType<PortButton>().Last().Bottom<=scroll.Height ||
                many.Height>Screen.FromPoint(Cursor.Position).WorkingArea.Height) throw new Exception("Long quick list or pinned controls");
        }
        using (var quickPanel = new QuickPanel(ports,MainRoutes(),CallRoutes(),delegate{},delegate{},delegate{},delegate{},delegate{},delegate{}))
        {
            quickPanel.Display();
            if (quickPanel.IsDisposed) throw new Exception("Quick panel closed before it could be captured");
            for(int i=0;i<2;i++) {
                string id=MainRoutes()[i];
                if(id!=null) quickPanel.Sync(i,audio.Level(id),audio.Muted(id));
                quickPanel.Controls.OfType<NavRail>().Single().Index=i;
                if(quickPanel.Controls.OfType<DeviceList>().Single(c=>c.Visible).Count!=ports[i].Count)
                    throw new Exception("Tray and panel device lists disagree");
                using (var bmp = new Bitmap(quickPanel.Width,quickPanel.Height)) {
                    quickPanel.DrawToBitmap(bmp,quickPanel.ClientRectangle); bmp.Save(Path.Combine(folder,i==0?"quick.png":"quick-input.png"));
                }
            }
        }
    }
    internal static void WaitFor(Func<bool> condition)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.ElapsedMilliseconds > 30000) throw new TimeoutException("Panel smoke condition");
            Application.DoEvents(); Thread.Sleep(3);
        }
    }
}

internal static class PanelSmokeTest
{
    internal static bool Synthetic;
    [STAThread] public static int Main(string[] args)
    {
        try
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Control.CheckForIllegalCrossThreadCalls=true;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            string folder = Environment.GetEnvironmentVariable("DESKAUDIO_SMOKE_DIR");
            new SettingsFile(folder, () => new Dictionary<string,string> { { "AutomaticUpdates","0" }, { "PreferNewOutput","0" }, { "EnableTuning","1" } });
            if (args[0]=="bridge") { TuningStream.CheckWindowsBridge(); return 0; }
            bool replay = args[0] == "replay";
            Theme.Palette(args.Contains("dark"));
            if (args.Length>2) Theme.PreviewScale=Single.Parse(args[2],System.Globalization.CultureInfo.InvariantCulture);
            AudioPanel.ReplayAudio fake=null;
            if (replay) fake=new AudioPanel.ReplayAudio();
            if (args[0]=="interaction" || args[0]=="displays") fake=new AudioPanel.InteractionAudio();
            if (args[0]=="landing") fake=new AudioPanel.LandingReplayAudio();
            if (args[0]=="discovery") fake=new AudioPanel.DiscoveryReplayAudio();
            if (args[0]=="gallery") fake=new AudioPanel.GalleryAudio();
            Synthetic=fake!=null;
            using (var open = new EventWaitHandle(false,EventResetMode.AutoReset))
            using (var form = new AudioPanel(true,open,fake ?? (PanelAudio)new AudioPanel.ReadOnlyAudio()))
            {
                Exception failure=null;
                bool observing=false;
                using (var loop=new ApplicationContext()) {
                    form.BeginInvoke((Action)delegate {
                      try {
                        if (replay) { form.SmokeReplay(fake); return; }
                        if (args[0]=="interaction") { form.SmokeInteraction(); return; }
                        if (args[0]=="displays") { form.SmokeDisplays(folder); return; }
                        if (args[0]=="landing") { form.SmokeLandingInterruptions(); return; }
                        if (args[0]=="discovery") { form.SmokeDiscovery(); return; }
                        if (args[0]=="gallery") { form.Gallery(folder); return; }
                        form.SmokeHardware();
                        if (args[0]=="view") { form.SmokeViews(folder); return; }
                        var process=Process.GetCurrentProcess();
                        var start=process.TotalProcessorTime;
                        var clock=Stopwatch.StartNew();
                        var stop=new System.Windows.Forms.Timer { Interval=22000 };
                        stop.Tick+=delegate {
                            stop.Stop(); stop.Dispose(); process.Refresh();
                            Console.WriteLine("Tray idle (22s): CPU {0:F3}% of host, working set {1:F1} MiB",
                                (process.TotalProcessorTime-start).TotalMilliseconds*100/clock.Elapsed.TotalMilliseconds/Environment.ProcessorCount,
                                process.WorkingSet64/1048576.0);
                            loop.ExitThread();
                        };
                        stop.Start(); observing=true;
                      } catch(Exception error) { failure=error; Console.Error.WriteLine(error); }
                      finally { if (!observing) loop.ExitThread(); }
                    });
                    Application.Run(loop);
                }
                if (failure!=null) return 1;
            }
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }
}
