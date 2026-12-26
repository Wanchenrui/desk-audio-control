using System;
using System.Collections.Generic;
using System.Linq;

internal static class SceneSwitchTest
{
    static int checks;
    static void Check(bool condition,string title)
    {
        if (!condition) throw new Exception(title);
        checks++;
    }
    static DecisionRecord Action(string result, string device, string scene, DateTime time)
    {
        var row = DecisionRecord.Create("test",device,scene,result);
        row.DeviceKey = device; row.Scene = scene; row.Utc = time;
        return row;
    }
    sealed class PairAudio : PanelAudio
    {
        public string[] Out = { "s","s","s" }, In = { "desk","hf","hf" };
        public bool FailOutput,StealInput;
        public override string[] Outputs() { return (string[])Out.Clone(); }
        public override string[] Inputs() { return (string[])In.Clone(); }
        public override void RouteInputs(string[] targets,string[] expected)
        {
            RouteTransaction.Apply(targets,i => In[i],(i,v) => In[i]=v,expected);
        }
        public override void RouteOutputs(string[] targets,string[] expected)
        {
            if (StealInput) In[2]="external";
            if (FailOutput) throw new InvalidOperationException("endpoint removed");
            RouteTransaction.Apply(targets,i => Out[i],(i,v) => Out[i]=v,expected);
        }
    }
    public static void Main()
    {
        var signals = new SceneSignals { Hour = 12 };
        Check(signals.Classify() == "日常","daytime baseline");
        foreach (var scene in new[] { "会议","音乐","影音","游戏","专注","录制" }) {
            signals.Foreground = scene;
            Check(signals.Classify() == scene,"foreground category " + scene);
        }
        signals.Foreground = null; signals.Capturing = true;
        Check(signals.Classify() == "录制" && signals.Guard() != null,"background recording");
        signals.Communicating = true;
        Check(signals.Classify() == "会议","call priority");
        signals = new SceneSignals { Hour = 23 };
        Check(signals.Classify() == "夜间","night");
        signals.Away = true;
        Check(signals.Classify() == "离开" && signals.Guard() != null,"idle or locked");
        signals = new SceneSignals { Unknown = true };
        Check(signals.Guard() != null,"unknown activity fails closed");
        signals = new SceneSignals { Camera = true };
        Check(signals.Classify()=="会议" && signals.Guard()!=null,"camera use protects meetings");
        signals = new SceneSignals { Hour=12, SharedBusy=true };
        Check(signals.Classify()=="日常" && signals.Guard()!=null,"unclassified shared stream stays protected");
        var shared = SwitchGuard.Evaluate(signals);
        var monitor=new SceneSignals { Hour=12,Foreground="游戏" };
        monitor.NoteCapture(true,false,123,123,"Cable");
        Check(monitor.Classify()=="游戏" && monitor.Guard()!=null && SwitchGuard.Evaluate(monitor).Code=="virtual_monitor"
            && SwitchGuard.Evaluate(monitor).MaxLevel==1,"non-default virtual system input permits only confirmation");
        monitor.NoteCapture(false,false,100,123,"Mic");
        Check(SwitchGuard.Evaluate(monitor).Blocked && monitor.CaptureLabel=="Mic","a second input wins over a monitor");
        foreach(var owner in new uint[]{0,72,123}) {
            var busy=new SceneSignals();
            busy.NoteCapture(true,owner==123,owner,123,"Audio");
            Check(SwitchGuard.Evaluate(busy).Blocked,"unknown owner, app and default virtual inputs remain protected");
        }
        Check(shared.MaxLevel == 1 && shared.Code == "shared_playback","unclassified playback permits confirmation");
        signals.Capturing = true;
        Check(SwitchGuard.Evaluate(signals).Blocked,"simultaneous capture still blocks a confirmed offer");
        signals = new SceneSignals { Hour=12, ControlForeground=true };
        Check(signals.ObservedScene("专注")=="专注","opening DeskAudio to accept an offer preserves foreground context");
        signals.Capturing=true;
        Check(signals.ObservedScene("专注")=="录制" && signals.Guard()!=null,"recording takes precedence over panel interaction");

        string appsPath=System.IO.Path.Combine(System.IO.Path.GetTempPath(),Guid.NewGuid().ToString("N")+".json");
        var appFile=new SceneApplications(appsPath);
        try {
            JsonFile.Save(appsPath,new Dictionary<string,string>{{"Chrome.exe","影音"},{"teams","音乐"},{"mycall","会议"}});
            var apps=appFile.Read();
            bool media;
            Check(SceneApplications.Category("chrome",apps,out media)=="影音" && !media,"browser mapping cannot relax shared call protection");
            Check(SceneApplications.Category("teams",apps,out media)=="会议" && !media,"protected application");
            Check(SceneApplications.Category("mycall",apps,out media)=="会议","user meeting app");
            System.IO.File.WriteAllText(appsPath,"{");
            Check(appFile.Read()==apps,"partial edit retains last usable file");
            JsonFile.Save(appsPath,new Dictionary<string,string>{{"MyCall","录制"}});
            Check(SceneApplications.Category("mycall",appFile.Read(),out media)=="录制","mapping reloads");
            System.IO.File.Delete(appsPath);
            Check(SceneApplications.Category("mycall",appFile.Read(),out media)==null,"removal restores defaults");
        } finally { if (System.IO.File.Exists(appsPath)) System.IO.File.Delete(appsPath); }

        int attempts=0;
        var recovered=SceneContext.ReadWithRetry(delegate {
            if (attempts++==0) throw new System.Runtime.InteropServices.COMException("busy",unchecked((int)0x80010001));
            return new SceneSignals { Capturing=true };
        });
        Check(attempts==2 && SwitchGuard.Evaluate(recovered).Code=="capture","retry obtains fresh capture evidence");
        attempts=0;
        var missing=SceneContext.ReadWithRetry(delegate {
            attempts++; throw new System.Runtime.InteropServices.COMException("missing",unchecked((int)0x80040154));
        });
        Check(attempts==1 && SwitchGuard.Evaluate(missing).Blocked && missing.ReadError.Contains("80040154"),"permanent failure records cause and blocks");
        var scenes = new SceneTracker();
        Check(!scenes.Observe("日常",0),"first snapshot only");
        Check(!scenes.Observe("音乐",1000) && !scenes.Observe("日常",9000),"transient scene discarded");
        Check(!scenes.Observe("音乐",10000) && scenes.Observe("音乐",20000),"stable change");
        Check(!scenes.Observe("游戏",21000) && !scenes.Observe("游戏",27000),"minimum residence");
        Check(scenes.Observe("游戏",36000),"stable after dwell");

        var quick=new SceneTracker(500,2000);
        quick.Observe("音乐",0); quick.Observe("专注",1400);
        Check(quick.NextCheck==2000,"next check uses later of debounce and minimum dwell");
        Check(!quick.Observe("专注",1900) && quick.Observe("专注",2000),"custom dwell and confirmation times");
        var immediateScene=new SceneTracker(0,0); immediateScene.Observe("音乐",0);
        Check(immediateScene.Observe("专注",1),"explicit zero dwell");
        var current = new RouteCandidate { Id="old", Name="音箱" };
        var usb = new RouteCandidate { Id="usb", Name="USB", Recent=true };
        var input = new SwitchEvidence { Scene="日常", Ranked=new[] { current,usb }, DefaultOutput="old", CanRestore=true, Sensitivity=50 };
        Check(input.Winner().Id=="usb" && input.SkipReason()==null,"rank arrival against incumbent");
        input.Ranked = new[] { usb,current,new RouteCandidate { Id="twin", Recent=true } };
        Check(input.SkipReason()!=null,"ambiguous challengers abstain");
        input.Ranked = new[] { current,usb }; usb.Recent=false;
        Check(input.SkipReason()!=null,"stable incumbent");
        usb.Headphones=true; input.Scene="夜间"; input.Sensitivity=100;
        Check(input.SkipReason()==null,"night fits headphones");
        input.Sessions=8; input.Sensitivity=0;
        Check(input.SkipReason()!=null,"session cost and conservative margin");
        usb.Recent=true; input.Sessions=0; input.Sensitivity=100;
        input.Guard="会议保护"; Check(input.SkipReason()=="会议保护","hard guard dominates score");
        input.Guard=null; input.Quiet=true;
        Check(input.SkipReason()!=null,"manual quiet");
        input.Quiet=false; input.CanRestore=false;
        Check(input.SkipReason()!=null,"missing previous role");
        var now = DateTime.UtcNow;
        var aged=Action("manual","a","音乐",now.AddDays(-14));
        Check(RouteTrust.From(new[]{aged},"a","音乐",now).Preference==4,"preference halves in fourteen days");
        var recent=Action("manual","a","音乐",now.AddMinutes(-1));
        Check(RouteTrust.From(new[]{recent},"a","音乐",now).Preference==8,"recent manual preference");
        var oldUndo=Action("undone","a","音乐",now.AddDays(-14));
        Check(RouteTrust.From(new[]{oldUndo},"a","音乐",now).Preference==-6,"old corrections decay too");
        Check(RouteTrust.From(Enumerable.Repeat(aged,10),"a","音乐",now).Preference==12,"even saturated scores decay");
        var observations=Enumerable.Range(0,8).Select(i=>Action("applied","usb","音乐",now.AddMinutes(-i-1))).ToList();
        Check(RouteFeedback.From(observations,"usb","音乐",now).Offset>0,"settled actions update posterior");
        observations[0].Imported=true;
        Check(RouteFeedback.From(observations,"usb","音乐",now).Offset==0,"insufficient local outcomes retain prior");
        var records = Enumerable.Range(1,3).Select(i => Action("applied","a","音乐",now.AddMinutes(-5+i))).ToList();
        Check(RouteTrust.From(records,"a","音乐",now).Level==3,"three settled actions earn silent level");
        Check(RouteTrust.From(records,"b","音乐",now).Level==2 && RouteTrust.From(records,"a","游戏",now).Level==2,"trust isolation");
        var undo = Action("undone","a","音乐",now); undo.Related=records.Last().Id; records.Add(undo);
        Check(RouteTrust.From(records,"a","音乐",now).Level==2,"undo after promotion lowers trust one level");
        undo.Imported=true;
        Check(RouteTrust.From(records,"a","音乐",now).Level==3,"imports never train");
        records.Clear(); records.Add(Action("applied","a","音乐",now));
        Check(RouteTrust.From(records,"a","音乐",now).Streak==0,"unsettled action gives no credit");
        var immediate = Action("undone","a","音乐",now.AddSeconds(3)); immediate.Related=records[0].Id;
        records.Add(immediate);
        Check(RouteTrust.From(records,"a","音乐",now.AddMinutes(1)).Level==1,"immediate undo demotes without positive credit");

        var alternating=Enumerable.Range(0,6).Select(i=>Action("manual",i%2==0?"A":"B","日常",now.AddSeconds(-90+5*i))).ToArray();
        Check(RouteTrust.From(alternating,"A","日常",now).Preference==0,"short auditions confer no preference");
        Check(RouteTrust.From(alternating,"B","日常",now).Preference==8,"only last sustained choice credited");
        alternating.Last().ObservedSeconds=0;
        Check(RouteTrust.From(alternating,"B","日常",now.AddDays(1)).Preference==0,"a closed panel cannot fabricate verified retention");
        alternating.Last().ObservedSeconds=31;
        Check(RouteTrust.From(alternating,"B","日常",now).Preference==8,"verified retention is positive");
        var stableManual=Enumerable.Range(1,4).Select(i=>Action("manual","A","日常",now.AddMinutes(-i))).ToList();
        Check(RouteTrust.From(stableManual,"A","日常",now).Level==2,"manual actions alone cannot grant silent switching");
        var mixed=new[]{Action("applied","A","日常",now.AddMinutes(-2)), Action("manual","B","音乐",now.AddSeconds(-105))};
        Check(RouteFeedback.From(mixed,"A","日常",now).Kept==0,"cross-scene quick switching is not retention");
        var confirmed=Enumerable.Range(1,4).Select(i=>Action("applied","A","日常",now.AddMinutes(-i))).ToList();
        foreach(var c in confirmed) c.Source="执行建议";
        Check(RouteTrust.From(confirmed,"A","日常",now).Level==2 && RouteFeedback.From(confirmed,"A","日常",now).Kept==0,
            "explicit confirmations are separate from autonomous successes");

        var bt = new SmartGroup { Kind="Bluetooth",Key="bt" };
        bt.Inputs.Add(new AudioItem { Id="hf-in" });
        bt.Outputs.Add(new AudioItem { Id="hf", Name="Hands-Free AG Audio" });
        Check(SmartPolicy.SelectStereo(bt,null,"hf")==null,"HFP alone blocked");
        bt.Outputs.Add(new AudioItem { Id="st", Name="Stereo" });
        Check(SmartPolicy.SelectStereo(bt,"hf","hf").Id=="st","automatic profile never chooses HFP over stereo");
        bt.Outputs[0].Name="Bluetooth"; bt.Outputs[0].Channels=1; bt.Outputs[1].Channels=2;
        Check(SmartPolicy.SelectStereo(bt,"hf","hf").Id=="st","localized mono profile rejected from observed format");
        var before = new[] { "desk","hf-in","hf-in" };
        Check(BluetoothPlan.InputTargets(bt,before,"desk").SequenceEqual(new[] { "desk","desk","desk" }),"move only headset input roles");
        Check(BluetoothPlan.InputTargets(bt,new[] { "desk","desk","desk" },null)==null,"independent input preserved");
        bool refused=false;
        try { BluetoothPlan.InputTargets(bt,before,null); } catch (InvalidOperationException) { refused=true; }
        Check(refused,"no unique independent microphone preserves both directions");
        var pair = new PairAudio();
        var outputs = new[] { "st","st","st" }; var inputs = new[] { "desk","desk","desk" };
        var previous = pair.Outputs(); var original = (string[])pair.In.Clone();
        pair.FailOutput=true; refused=false;
        try { pair.RoutePair(outputs,previous,inputs,original); } catch (InvalidOperationException) { refused=true; }
        Check(refused && pair.In.SequenceEqual(original) && pair.Out.SequenceEqual(previous),"second flow failure restores first");
        pair.StealInput=true; refused=false;
        try { pair.RoutePair(outputs,previous,inputs,original); } catch (InvalidOperationException) { refused=true; }
        Check(refused && pair.In.SequenceEqual(new[]{"desk","hf","external"}),"paired rollback restores only owned input roles");
        pair.FailOutput=false; pair.In=(string[])original.Clone(); refused=false;
        try { pair.RoutePair(outputs,previous,inputs,original); } catch (InvalidOperationException) { refused=true; }
        Check(refused && pair.In.SequenceEqual(new[]{"desk","hf","external"}) && pair.Out.SequenceEqual(previous),
            "recheck the microphone after committing playback");
        pair.StealInput=false; pair.In=(string[])original.Clone();
        pair.FailOutput=false; pair.RoutePair(outputs,previous,inputs,original);
        pair.In[2]="outside"; refused=false;
        try { pair.RoutePair(previous,outputs,original,inputs); } catch (InvalidOperationException) { refused=true; }
        Check(refused && pair.Out.SequenceEqual(outputs) && pair.In[2]=="outside","conflicting capture role prevents paired undo");
        pair.In[2]="desk"; pair.RoutePair(previous,outputs,original,inputs);
        Check(pair.In.SequenceEqual(original) && pair.Out.SequenceEqual(previous),"paired undo restores both flows");
        var intent=Action("prepared","bt","音乐",now); intent.Before=previous; intent.Target="st";
        intent.InputBefore=original; intent.InputAfter=inputs;
        pair.In=(string[])inputs.Clone(); pair.Out[0]="st";
        pair.Restore(intent);
        Check(pair.In.SequenceEqual(original) && pair.Out.SequenceEqual(previous),"restart after partial pair can recover");
        pair.In[0]="outside"; refused=false;
        try { pair.Restore(intent); } catch (InvalidOperationException) { refused=true; }
        Check(refused && pair.In[0]=="outside","interrupted undo respects external changes");
        Console.WriteLine(checks + " scene, scoring, trust and Bluetooth checks passed.");
    }
}
