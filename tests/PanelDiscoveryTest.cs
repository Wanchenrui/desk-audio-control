using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

// The hidden form runs its normal WinForms message loop. Only the audio backend,
// device notifications and config directory are substituted by the smoke harness.
internal sealed partial class AudioPanel
{
    internal sealed class DiscoveryReplayAudio : ReplayAudio
    {
        internal volatile bool Denied, Broken;
        internal int FullReads, WriteAttempts;
        internal Action OnRead, AfterInventory;

        internal DiscoveryReplayAudio()
        {
            string folder=Environment.GetEnvironmentVariable("DESKAUDIO_SMOKE_DIR");
            if (String.IsNullOrEmpty(folder) || !Same(folder,AppConfig.Folder) || !Same(folder,LocalSettings.Folder))
                throw new InvalidOperationException("Discovery replay requires isolated application data.");
            // Make a pending scene due on the next tick, without waiting 15 seconds.
            LocalSettings.Put("SceneConfirmMs","100");
            LocalSettings.Put("SceneDwellMs","0");
            Roles=Three("old-music");
            Levels["usb"]=20;
        }

        public override List<SmartGroup> Scan()
        {
            Interlocked.Increment(ref FullReads);
            return ReadInventory();
        }
        public override List<SmartGroup> ScanChanged(string[] ids) { return ReadInventory(); }

        List<SmartGroup> ReadInventory()
        {
            var start=Interlocked.Exchange(ref OnRead,null);
            if (start!=null) start();
            var rows=base.Scan();
            if (Broken) throw new InvalidOperationException("Simulated endpoint collection failure");
            if (Denied) {
                // Use the real incomplete-inventory marker. A metadata failure on
                // one device must not erase the others or count as a new arrival.
                var cache=new AudioDiscovery.Cache(
                    (flow,warn)=>rows.SelectMany(g=>flow==0 ? g.Outputs : g.Inputs).ToList(),
                    (id,warn)=>{ throw new Exception("Unexpected incremental read"); },
                    p=>{
                        if (p.Id=="usb") throw new UnauthorizedAccessException("Simulated metadata denial");
                        return new AudioDiscovery.Evidence { Item=p,Adapter=p.Name,Form=1,Sensed=true };
                    });
                rows=cache.Read(null);
            }
            var after=Interlocked.Exchange(ref AfterInventory,null);
            if (after!=null) after();
            return rows;
        }

        void UnexpectedWrite()
        {
            Interlocked.Increment(ref WriteAttempts);
            throw new InvalidOperationException("Discovery attempted to mutate audio");
        }
        public override void RouteOutputs(string[] target,string[] before) { UnexpectedWrite(); }
        public override void RouteInputs(string[] target,string[] before) { UnexpectedWrite(); }
        public override void SetLevel(string id,int value) { UnexpectedWrite(); }
        public override void SetMuted(string id,bool value) { UnexpectedWrite(); }
    }

    static void DiscoveryCheck(bool result,string scenario)
    {
        if (!result) throw new Exception("Discovery replay: "+scenario);
    }

    void WaitDiscovery(Func<bool> ready,string scenario)
    {
        long deadline=clock.ElapsedMilliseconds+5000;
        WaitFor(()=>ready() || clock.ElapsedMilliseconds>=deadline);
        DiscoveryCheck(ready(),scenario+" (last error: "+(lastScanError ?? "none")+")");
    }

    void RefreshDiscovery(DiscoveryReplayAudio device)
    {
        int before=device.FullReads;
        bus.Publish(ScanReason.Refresh);
        PumpScanner();
        WaitDiscovery(()=>device.FullReads>before && !gate.Running && !gate.Pending,"manual full read");
    }

    void LateDefault(DiscoveryReplayAudio device,int flow,string id)
    {
        var baseline=stableGroups;
        // Windows reports a new media default after enumeration, but before
        // the panel asks for roles. The corresponding endpoint is not ready.
        device.AfterInventory=delegate {
            if (flow==0) device.Roles=Three(id); else device.MicRoles=Three(id);
        };
        RefreshDiscovery(device);
        DiscoveryCheck(incomplete && observed.Unknown && Object.ReferenceEquals(stableGroups,baseline),
            "a default missing from its own flow must invalidate the snapshot");
        DiscoveryCheck(chosen[flow]==null && !volume[flow].Enabled && !mute[flow].Enabled,
            "a missing default must not leave a fader attached to another device");
        int reads=device.FullReads;
        long started=clock.ElapsedMilliseconds;
        DiscoveryCheck(nextScan<=started+500,"missing default schedules a prompt full retry");
        // No Added/State/Default callback follows. Only the scheduled retry can discover it.
        if (flow==0) device.Connected=true; else device.Bluetooth=true;
        WaitDiscovery(()=>!gate.Running && !incomplete && chosen[flow]!=null && Same(chosen[flow].Id,id),
            "default appeared without a final activation callback");
        DiscoveryCheck(device.FullReads>reads && ports[flow].Count(p=>Same(p.Port.Id,id))==1 &&
            lists[flow].Count==ports[flow].Count,"recovered default appears exactly once");
        Console.WriteLine("PASS missing {0} default recovered without notification in {1} ms",
            flow==0 ? "output" : "input",clock.ElapsedMilliseconds-started);
    }

    void DiscoveryBackoff(DiscoveryReplayAudio device,bool partial)
    {
        journal.Clear();
        var choice=DecisionRecord.Create("fixture","speaker","fixture","manual");
        choice.Utc=DateTime.UtcNow.AddSeconds(-31);
        choice.Target="old-music"; choice.DeviceKey="old-music";
        TrackChoice(choice);
        stayFrom=clock.ElapsedMilliseconds-31000;
        var baseline=stableGroups;
        preferNew=true; autonomy=3; quietUntil=0;
        device.Connected=true; device.Denied=partial; device.Broken=!partial;
        scenes.Observe("游戏",clock.ElapsedMilliseconds-100);
        DiscoveryCheck(scenes.NextCheck<=clock.ElapsedMilliseconds,"scene check is already due");
        RefreshDiscovery(device);
        if (partial)
            DiscoveryCheck(incomplete && observed.Unknown && AudioDiscovery.IsPartial(groups) &&
                ports[0].Any(v=>v.Port.Id=="usb"),"denied metadata keeps usable ports visible");
        else DiscoveryCheck(lastScanError!=null,"a collection error is reported");
        DiscoveryCheck(Object.ReferenceEquals(stableGroups,baseline) && pendingRoute==null && awaitingStay==null,
            "a failed scan must not replace the policy baseline or confirm a choice");
        long due=nextScan, started=-1;
        int reads=device.FullReads;
        DiscoveryCheck(due<=clock.ElapsedMilliseconds+500 && scenes.NextCheck<=clock.ElapsedMilliseconds,
            "a due scene and the first discovery retry overlap");
        device.OnRead=()=>Interlocked.Exchange(ref started,clock.ElapsedMilliseconds);
        WaitDiscovery(()=>device.FullReads>reads && !gate.Running,"first automatic retry");
        DiscoveryCheck(Interlocked.Read(ref started)>=due && nextScan>=started+700,
            "overdue scene check bypassed discovery backoff");
        var records=journal.Records();
        DiscoveryCheck(records.Single(r=>r.Id==choice.Id).ObservedSeconds==0 &&
            records.All(r=>r.Id==choice.Id || r.Result=="anomaly") && device.WriteAttempts==0,
            "an unreliable snapshot must not learn, route or record false plug events");
        if (!partial) DiscoveryCheck(records.Count(r=>r.Result=="anomaly")==1,"duplicate failure deduplication");
        device.Connected=device.Denied=device.Broken=false;
        preferNew=false;
        WaitDiscovery(()=>!gate.Running && !incomplete && lastScanError==null && !Object.ReferenceEquals(stableGroups,baseline),
            "automatic recovery after the fault clears");
        DiscoveryCheck(!journal.Records().Any(r=>r.Result=="connected" || r.Result=="removed") &&
            scenes.NextCheck==Int64.MaxValue && !observed.Unknown,"recovery reconciles against the last good inventory");
        Console.WriteLine("PASS {0} suppresses routing and learning; a due scene respects retry and recovery",
            partial ? "partial metadata" : "failed collection");
    }

    void LateProfiles(DiscoveryReplayAudio device)
    {
        device.Bluetooth=true; device.HfpOnly=true;
        device.MicRoles=Three("desk");
        RefreshDiscovery(device);
        int before=device.FullReads;
        // Announce HFP during an in-flight read. The stereo profile becomes
        // active only after the first delayed check, with no second callback.
        device.AfterInventory=delegate { device.Connected=true; bus.Publish(ScanReason.Added,"hf"); };
        long started=clock.ElapsedMilliseconds;
        bus.Publish(ScanReason.Refresh);
        WaitDiscovery(()=>!gate.Running && ports[0].Any(v=>v.Port.Id=="hf"),"HFP arrived during enumeration");
        DiscoveryCheck(device.FullReads>=before+2 && !ports[0].Any(v=>v.Port.Id=="usb") &&
            nextScan<=clock.ElapsedMilliseconds+850,"new topology starts a full read and early recheck");
        int first=device.FullReads;
        WaitDiscovery(()=>device.FullReads>first && !gate.Running,"early profile recheck");
        DiscoveryCheck(!ports[0].Any(v=>v.Port.Id=="usb") && nextScan<=started+3100,
            "a successful early scan must retain the late profile recheck");
        device.HfpOnly=false;
        WaitDiscovery(()=>!gate.Running && ports[0].Any(v=>v.Port.Id=="usb"),"late A2DP without a callback");
        DiscoveryCheck(ports[0].Count==3 && ports[1].Count==2 &&
            ports[0].Select(p=>p.Port.Id).Distinct().Count()==3 && chosen[0].Id=="old-music" &&
            chosen[1].Id=="desk" && device.WriteAttempts==0,"late endpoints preserve both default faders");
        Console.WriteLine("PASS concurrent topology change and silent late stereo, {0} outputs / {1} inputs in {2} ms",
            ports[0].Count,ports[1].Count,clock.ElapsedMilliseconds-started);
    }

    void SlowDiscovery(DiscoveryReplayAudio device)
    {
        var baseline=stableGroups;
        int ticks=0;
        EventHandler tick=delegate { if (gate.Running) ticks++; };
        timer.Tick+=tick;
        // Only the synthetic enumerator sleeps. The actual window timer
        // must continue to run while a stale but otherwise complete read ages.
        device.OnRead=delegate { Thread.Sleep(2600); };
        try { RefreshDiscovery(device); }
        finally { timer.Tick-=tick; }
        DiscoveryCheck(ticks>=3 && incomplete && observed.Unknown && !AudioDiscovery.IsPartial(groups) &&
            Object.ReferenceEquals(stableGroups,baseline),"an old result must not stall the UI or drive policy");
        WaitDiscovery(()=>!gate.Running && !incomplete && !Object.ReferenceEquals(stableGroups,baseline),
            "slow read retried without another notification");
        Console.WriteLine("PASS slow scan rejected, window serviced {0} timer ticks before automatic recovery",ticks);
    }

    internal void SmokeDiscovery()
    {
        var device=(DiscoveryReplayAudio)audio;
        WaitDiscovery(()=>stableGroups!=null && !gate.Running && !gate.Pending,"startup");
        preferNew=tuneEnabled=false;
        nextPoll=Int64.MaxValue; // Ignore unrelated foreground-window changes.
        timer.Interval=60;
        LateDefault(device,0,"usb");
        LateDefault(device,1,"desk");
        device.Connected=device.Bluetooth=false;
        device.Roles=Three("old-music"); device.MicRoles=new string[3];
        RefreshDiscovery(device);
        DiscoveryBackoff(device,true);
        DiscoveryBackoff(device,false);
        LateProfiles(device);
        SlowDiscovery(device);
        DiscoveryCheck(device.WriteAttempts==0,"no audio writes");
    }
}
