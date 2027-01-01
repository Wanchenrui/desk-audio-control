using System;
using System.Linq;
using System.Runtime.InteropServices;

internal sealed partial class AudioPanel
{
    internal sealed class LandingReplayAudio : ReplayAudio
    {
        internal string Unreadable,NoMute;
        internal int Gains,DelayAfterWrite,Delays;
        internal string[] Mixed;
        public override void RouteOutputs(string[] targets,string[] expected)
        {
            base.RouteOutputs(targets,expected);
            Delays=DelayAfterWrite; DelayAfterWrite=0;
            Mixed=new[]{targets[0],expected[1],targets[2]};
        }
        public override string[] Outputs()
        {
            if (Delays>0) { Delays--; return (string[])Mixed.Clone(); }
            return base.Outputs();
        }
        internal LandingReplayAudio() { Connected=true; }
        public override int Level(string id)
        {
            if (id==Unreadable) throw new COMException("test endpoint has no volume interface");
            return base.Level(id);
        }
        public override bool Muted(string id)
        {
            if (id==NoMute) throw new NotSupportedException("test endpoint has no mute interface");
            return base.Muted(id);
        }
        public override void SetLevel(string id,int value)
        {
            Gains++;
            base.SetLevel(id,value);
        }
    }

    internal void SmokeLandingInterruptions()
    {
        var device=(LandingReplayAudio)audio;
        preferNew=false;
        WaitFor(()=>hasSnapshot && !gate.Running && !gate.Pending);
        const string speaker="old-music", phones="usb";
        var source=groups.Single(g=>g.Key==speaker);
        int checks=0;
        Action<bool,string> check=(ok,label)=>{ if (!ok) throw new Exception(label); checks++; };
        Func<string,VolumeChange> prepare=id=>PrepareLanding(id,device.Roles[1],Guid.NewGuid().ToString("N"),true);
        Action<string,VolumeChange> commit=(id,change)=>{
            var before=device.Outputs();
            var after=new[] { id,id,before[2] };
            try { device.RouteOutputs(after,before); }
            catch { AbortLanding(change,before); throw; }
            defaultOut=id; expectedOutputs=after;
            BeginFade(change);
        };
        Action<string> reject=id=>{
            var change=prepare(id);
            device.RejectRoute=true;
            bool refused=false;
            try { commit(id,change); }
            catch (InvalidOperationException) { refused=true; }
            finally { device.RejectRoute=false; }
            check(refused,"test switch did not fail");
        };

        // Drive ticks directly so a fast return never depends on a real timer.
        tuneEnabled=false;
        ConfirmHighLevel=text=>text.Contains("88%");
        check(CheckUnattenuated(phones,device.Outputs(),null,true),"disabled tuning bypassed or blocked confirmation");
        commit(phones,prepare(phones));
        commit(speaker,prepare(speaker));
        check(device.Gains==0 && ramp==null,"disabled tuning changed a device");
        tuneEnabled=true;
        device.Unreadable=speaker;
        bool warned=false;
        ConfirmHighLevel=text=>{ warned=text.Contains("88%"); return false; };
        check(prepare(phones)==null && !CheckUnattenuated(phones,device.Outputs(),null,true) && warned,
            "source without volume skipped headphone confirmation");
        bool refusedAutomatic=false;
        try { PrepareLanding(phones,speaker,"auto"); }
        catch (COMException) { refusedAutomatic=true; }
        check(refusedAutomatic,"an automatic route ignored an unreadable source");
        device.Unreadable=phones;
        ConfirmHighLevel=text=>{ warned=text.Contains("无法读取"); return false; };
        warned=false;
        check(prepare(phones)==null && !CheckUnattenuated(phones,device.Outputs(),null,true) && warned,
            "target without volume skipped confirmation");
        device.Unreadable=null; device.NoMute=speaker;
        ConfirmHighLevel=text=>text.Contains("88%");
        var raw=prepare(phones);
        check(raw==null && CheckUnattenuated(phones,device.Outputs(),null,true),"source without mute blocked a confirmed route");
        commit(phones,raw);
        device.NoMute=null;
        commit(speaker,prepare(speaker));
        check(device.Gains==0 && device.Level(phones)==88,"unavailable volume interface changed gain");
        ConfirmHighLevel=null;

        for (int i=0;i<12;i++) {
            int level=device.Level(phones);
            var tx=prepare(phones);
            check(tx!=null && tx.Original==88 && tx.Plan.Target==35 && tx.Next==11 && tx.Next<=level,
                "rapid re-entry compounded attenuation or lost the original gain");
            commit(phones,tx);
            for (int tick=0;tick<i%3;tick++) AdvanceLanding();
            int held=device.Level(phones),writes=device.Gains;
            commit(speaker,prepare(speaker));
            check(ramp==null && device.Gains==writes && device.Level(phones)==held && device.Level(speaker)==55,
                "leaving an endpoint raised or zeroed a device");
        }
        var paused=levels.Saved(phones);
        check(paused.Original==88 && paused.Next>11 && paused.Plan==null,"disk checkpoint lost undo or retained a live plan");
        reject(phones);
        check(device.Level(phones)==paused.Next && levels.Owns(phones,paused.Owner),"failed re-entry discarded the previous checkpoint");
        staged["HeadphoneCeiling/usb"]=7;
        var limited=prepare(phones);
        check(limited.Plan.Target==7 && limited.Next<=paused.Next,"return ignored a newly lowered ceiling");
        AbortLanding(limited,device.Outputs());
        staged.Remove("HeadphoneCeiling/usb");
        var readsBeforeCall=device.Gains;
        device.ActiveCall=true;
        check(prepare(phones)==null && device.Gains==readsBeforeCall,"protected call resumed an old fade");
        device.ActiveCall=false;

        var current=prepare(phones);
        commit(phones,current);
        int initial=device.Level(phones);
        switching=true;
        AdvanceLanding();
        switching=false;
        awaitingReadback[0]=new RouteRequest();
        AdvanceLanding();
        awaitingReadback[0]=null;
        check(device.Level(phones)==initial && rampTick==0,"advanced the fade before the route was confirmed");
        AdvanceLanding();
        int audible=device.Level(phones);
        BeginFade(null);
        check(ramp==current,"unchanged output stopped an active fade");
        source.Forms[speaker]=3;
        reject(speaker);
        source.Forms.Remove(speaker);
        check(ramp==current && device.Level(phones)==audible && device.Level(speaker)==55,
            "a failed departure modified the current fade or the destination");
        for (int i=0;i<20;i++) AdvanceLanding();
        check(ramp==null && device.Level(phones)==35,"the interrupted fade did not settle at its original ceiling");
        commit(speaker,prepare(speaker));
        RollbackLevel(phones,current.Owner);
        check(device.Level(phones)==88 && levels.Saved(phones)==null,"explicit undo lost the original level");

        commit(phones,prepare(phones));
        commit(speaker,prepare(speaker));
        device.Levels[phones]=17;
        var edited=prepare(phones);
        check(edited.Original==17 && edited.Plan.Target==17,"a manual edit revived an older fade");
        commit(phones,edited);
        device.Levels[phones]=23;
        AdvanceLanding();
        bool refusedUndo=false;
        try { levels.Restore(phones,edited.Owner); }
        catch (InvalidOperationException) { refusedUndo=true; }
        check(ramp==null && refusedUndo && device.Level(phones)==23,"a manual edit was overwritten");
        commit(speaker,prepare(speaker));
        device.Levels[phones]=88;
        commit(phones,prepare(phones));
        commit(speaker,null); // A protected switch can bypass PrepareLanding.
        int inactive=device.Level(phones);
        device.SetMuted(phones,true);
        check(prepare(phones)==null && device.Level(phones)==inactive,"muted endpoint resumed a fade");
        device.SetMuted(phones,false);
        levels.Begin(phones,"another-session",inactive,inactive);
        var replaced=prepare(phones);
        check(replaced.Original==inactive && replaced.Plan.Target==inactive,"another session's level was raised");
        AbortLanding(replaced,device.Outputs());
        device.Levels[phones]=88;
        commit(phones,prepare(phones));
        commit(speaker,null);
        pausedFades[phones].ResumeUntil=clock.ElapsedMilliseconds;
        var expired=prepare(phones);
        check(expired.Original==inactive && expired.Plan.Target==inactive,"an expired fade resumed at a higher level");
        AbortLanding(expired,device.Outputs());
        device.Levels[phones]=1;
        var quiet=prepare(phones);
        check(quiet.Next==1 && quiet.Plan.Target==1,"a low but audible endpoint became silent");
        AbortLanding(quiet,device.Outputs());
        int prior=device.Gains;
        device.ActiveCall=true;
        check(prepare(phones)==null && device.Gains==prior,"a protected call changed gain");
        device.ActiveCall=false; device.VirtualMonitor=true;
        check(prepare(phones)==null && device.Gains==prior,"a protected virtual input changed gain");
        device.VirtualMonitor=false;
        // A new enumerator can initially return console=new, media=old.
        // Even if the mixed view lasts for the entire first readback, the
        // follow-up snapshot must finish the fade without writing roles again.
        foreach(int reads in new[]{1,4}) {
            StopLanding(); pausedFades.Clear(); device.Levels[phones]=88;
            int priorWrites=device.Writes;
            device.DelayAfterWrite=reads;
            SmokePick(groups.Single(g=>g.Key==phones).Outputs[0]); Settled();
            check(device.Writes==priorWrites+1 && awaitingReadback[0]==null && ramp!=null && ramp.Endpoint==phones,
                "a transient mixed role read stranded the fade at its initial gain");
            for (int tick=0;tick<20;tick++) AdvanceLanding();
            check(ramp==null && device.Level(phones)==35,"the confirmed output never reached its planned gain");
            SmokePick(groups.Single(g=>g.Key==speaker).Outputs[0]); Settled();
        }
        Console.WriteLine("Landing interruptions: {0} checks including 12 rapid returns, unreadable sources and guarded undo.",checks);
    }
}
