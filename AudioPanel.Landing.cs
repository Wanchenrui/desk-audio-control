using System;
using System.Linq;
using System.Windows.Forms;

internal sealed partial class AudioPanel
{
    readonly Timer landingTimer=new Timer { Interval=140 };
    VolumeTuning levels;
    VolumeChange ramp;
    LevelPlan rampPlan;
    int rampTick;
    bool rampHeadphones,rampConfirmed;
    bool tuneEnabled=LocalSettings.Get("EnableTuning")=="1";
    string observedPort,learnKey,learnPort;
    int observedLevel,learnLevel;
    long learnAt;

    void InitLanding()
    {
        levels=new VolumeTuning(AppConfig.Store,audio.Level,audio.SetLevel);
        landingTimer.Tick+=delegate { AdvanceLanding(); };
    }
    void StopLanding()
    {
        landingTimer.Stop(); ramp=null; observedPort=null;
    }
    void QueueComfort(string key,string port,int level,long delay)
    {
        if (!tuneEnabled) return;
        learnKey=key; learnPort=port; learnLevel=level; learnAt=clock.ElapsedMilliseconds+delay;
    }
    void ObserveComfort()
    {
        if (!tuneEnabled || ramp!=null || defaultOut==null) return;
        var g=groups.FirstOrDefault(x=>!x.Virtual && ContainsId(x.Outputs,defaultOut));
        if (g==null) return;
        int n=audio.Level(defaultOut);
        if (observedPort==defaultOut && n!=observedLevel)
            QueueComfort(g.Key,defaultOut,n,3000);
        observedPort=defaultOut; observedLevel=n;
    }
    void LearnIfDue()
    {
        if (learnPort==null || clock.ElapsedMilliseconds<learnAt) return;
        string id=learnPort; learnPort=null;
        if (tuneEnabled && ramp==null && audio.Level(id)==learnLevel && !audio.Muted(id) && audio.TuningGuard()==null)
            RememberLevel(learnKey,id,learnLevel);
    }

    GainPoint[] DeviceGain(string id)
    {
        try { return audio.GainPoints(id); }
        catch (System.Runtime.InteropServices.COMException) { return new GainPoint[0]; }
        catch (NotSupportedException) { return new GainPoint[0]; }
    }
    void RememberLevel(string key,string id,int level)
    {
        var curve=DeviceGain(id);
        levels.Learn(key,level,LevelPlanner.MeasuredDb(curve,level));
    }
    static bool Headphones(SmartGroup g,string id)
    {
        if (g==null) return false;
        int form; g.Forms.TryGetValue(id,out form);
        string mode=SmartPolicy.Mode(g);
        return mode=="headphones" || mode=="duplex" || form==3 || form==5 ||
            g.Outputs.Any(p=>Same(p.Id,id) && IsHeadphoneName(p.Name+" "+g.Name));
    }
    int HighLevel(string target,string source,SmartGroup g)
    {
        if (Same(source,target) || !Headphones(g,target) || audio.Muted(target)) return 0;
        int level=audio.Level(target);
        return level>Math.Min(35,SliderValue("HeadphoneCeiling/"+g.Key,60,1,60)) ? level : 0;
    }
    internal Func<string,bool> ConfirmHighLevel { get; set; }
    bool CheckUnattenuated(string target,string[] before,string reason,bool interactive)
    {
        var g=groups.FirstOrDefault(x=>ContainsId(x.Outputs,target));
        int high=HighLevel(target,before[1],g);
        if (high==0) return true;
        if (!interactive) return false;
        string text=g.Name+" 当前音量为 "+high+"%。\r\n"+(reason ?? "本次未启用淡入")+
            "，切换后将直接按当前音量播放。\r\n\r\n确定要切换吗？";
        bool accepted=ConfirmHighLevel!=null ? ConfirmHighLevel(text) :
            MessageBox.Show(Visible ? this : null,text,"确认耳机音量",MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
        if (!accepted) return false;
        if (!SameRoles(before,audio.Outputs()) || audio.Level(target)!=high)
            throw new InvalidOperationException("确认期间音量或默认设备已变化，请重新选择");
        return true;
    }
    // Return the durable volume intent to the caller before changing the default roles.
    VolumeChange PrepareLanding(string target,string source,string owner,bool confirmed=false)
    {
        StopLanding(); learnPort=null;
        if (!tuneEnabled || Same(source,target) || target==null || source==null) return null;
        var g=groups.FirstOrDefault(x=>!x.Virtual && ContainsId(x.Outputs,target));
        if (g==null || audio.Muted(target)) return null;
        var old=groups.FirstOrDefault(x=>ContainsId(x.Outputs,source));
        bool phones=Headphones(g,target);
        int original=audio.Level(target);
        if (original==0) return null;
        var history=levels.Samples(g.Key);
        if (!phones && history.Length==0 && audio.Level(source)!=0 && !audio.Muted(source)) return null;
        int sourceLevel=audio.Muted(source) ? 0 : audio.Level(source);
        var now=DateTime.UtcNow;
        rampPlan=LevelPlanner.Plan(sourceLevel,original,DeviceGain(source),DeviceGain(target),
            old==null ? new ComfortSample[0] : levels.Samples(old.Key),history,phones,
            LevelPlanner.Night(now.ToLocalTime().Hour),now,SliderValue("HeadphoneCeiling/"+g.Key,60,1,60));
        rampHeadphones=phones; rampConfirmed=confirmed;
        if (original==rampPlan.Target && !phones) return null;
        if (audio.Muted(target) || LandingBlocked()) return null;
        try { return levels.Begin(target,owner,rampPlan.Start,original); }
        catch { RollbackLevel(target,owner); throw; }
    }
    bool LandingBlocked()
    {
        if (!rampConfirmed) return audio.TuningGuard()!=null;
        var guard=audio.RouteGuard(audio.Outputs());
        return guard.Blocked || guard.Code=="virtual_monitor";
    }
    static bool IsHeadphoneName(string text)
    {
        return new[]{"耳机","耳麦","headphone","headset","earbuds","airpods"}.Any(s=>text.IndexOf(s,StringComparison.OrdinalIgnoreCase)>=0);
    }
    void BeginFade(VolumeChange change)
    {
        if (change==null) return;
        ramp=change; rampTick=0;
        landingTimer.Start();
    }
    void AdvanceLanding()
    {
        var tx=ramp;
        if (tx==null) return;
        try {
            if (!tuneEnabled || !Same(audio.Default(0,1),tx.Endpoint) || audio.Muted(tx.Endpoint) ||
                audio.Level(tx.Endpoint)!=tx.Next || LandingBlocked())
            { StopLanding(); return; }
            rampTick++;
            if (rampHeadphones && audio.Peak(tx.Endpoint)>=.94f) {
                levels.Step(tx,Math.Max(0,tx.Next-Math.Max(4,tx.Next/4)));
                StopLanding(); Notify("检测到接近满幅的峰值，已降低耳机音量");
                Activity("柔着陆",NameFor(tx.Endpoint,0),"切换后检测到高峰值，已降低音量","tuned"); return;
            }
            if (rampTick<=rampPlan.Steps.Length) levels.Step(tx,rampPlan.Steps[rampTick-1]);
            if (rampTick>=rampPlan.MonitorTicks) StopLanding();
        } catch (Exception e) { StopLanding(); Fail("淡入已停止 · "+e.Message); }
    }
    void AbortLanding(VolumeChange tx,string[] before)
    {
        if (tx==null) return;
        try {
            if (!SameRoles(audio.Outputs(),before)) { Fail("输出角色已变化，可在声音调优中还原音量"); return; }
            RollbackLevel(tx.Endpoint,tx.Owner);
        } catch (Exception error) { Fail("音量还原 · "+error.Message); }
    }
    void RollbackLevel(string endpoint,string owner)
    {
        if (ramp!=null && ramp.Owner==owner) StopLanding();
        if (!levels.Owns(endpoint,owner)) return;
        try {
            if (audio.TuningGuard()!=null) throw new InvalidOperationException("设备正在使用，可稍后从声音调优还原");
            levels.Restore(endpoint,owner); observedPort=null;
        } catch (Exception error) { Fail("音量还原 · "+error.Message); }
    }
}
