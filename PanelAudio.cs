using System;
using System.Linq;
using System.Collections.Generic;

// Windows boundary for discovery and role changes. The integration test substitutes audio hardware.
internal class PanelAudio
{
    internal Action OutputWritesComplete { get; set; }
    readonly AudioDiscovery.Cache discovery=new AudioDiscovery.Cache();
    public virtual List<SmartGroup> Scan() { return discovery.Read(null); }
    public virtual List<SmartGroup> ScanChanged(string[] changed) { return discovery.Read(changed); }
    public virtual string Default(int flow,int role) { return AudioCore.Default(flow,role); }
    public virtual string[] Outputs() { return AudioCore.Defaults(0); }
    public virtual string[] Inputs() { return AudioCore.Defaults(1); }
    public virtual void RouteOutputs(string[] targets,string[] expected) { AudioCore.RouteRoles(targets,0,expected,OutputWritesComplete); }
    public virtual void RouteInputs(string[] targets,string[] expected) { AudioCore.RouteRoles(targets,1,expected); }
    volatile string[] virtualInputs;
    public virtual SceneSignals Context(List<SmartGroup> groups,string[] roles,string[] inputRoles=null)
    {
        var ids=groups.Where(g=>g.Virtual).SelectMany(g=>g.Inputs).Select(p=>p.Id).ToArray();
        virtualInputs=ids;
        return SceneContext.Read(groups.SelectMany(g => g.Inputs),groups.SelectMany(g => g.Outputs),roles,true,true,ids,inputRoles);
    }
    public virtual GainPoint[] GainPoints(string id) { return AudioCore.GainPoints(id); }
    public virtual int Level(string id) { return AudioCore.Volume(id); }
    public virtual void SetLevel(string id,int value) { AudioCore.SetVolume(id,value); }
    public virtual bool Muted(string id) { return AudioCore.Muted(id); }
    public virtual void SetMuted(string id,bool value) { AudioCore.SetMute(id,value); }
    public virtual float Peak(string id) { return AudioCore.Peak(id); }
    public virtual string TuningGuard()
    {
        return SceneContext.ReadLive(Outputs,true).Guard();
    }
    public virtual SwitchGuard RouteGuard(string[] roles)
    {
        return SwitchGuard.Evaluate(SceneContext.ReadLive(()=>roles,false,virtualInputs));
    }

    public void RoutePair(string[] outputs,string[] before,string[] inputs,string[] beforeInputs)
    {
        if (!Outputs().SequenceEqual(before,StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException("默认输出已经变化");
        if (inputs == null) { RouteOutputs(outputs,before); return; }
        RouteInputs(inputs,beforeInputs);
        bool routed=false;
        try {
            RouteOutputs(outputs,before);
            routed=true;
            if (!Inputs().SequenceEqual(inputs,StringComparer.OrdinalIgnoreCase))
                throw new InvalidOperationException("切换时话筒角色已被其他程序修改");
        }
        catch (Exception failure)
        {
            var failures=new List<Exception> { failure };
            if (routed) {
                try { RestoreOwned(Outputs(),outputs,before,RouteOutputs); }
                catch (Exception rollback) { failures.Add(rollback); }
            }
            try { RestoreOwned(Inputs(),inputs,beforeInputs,RouteInputs); }
            catch (Exception rollback) { failures.Add(rollback); }
            if (failures.Count>1) throw new InvalidOperationException("配对切换失败，部分角色未能恢复",new AggregateException(failures));
            throw;
        }
    }
    static void RestoreOwned(string[] current,string[] applied,string[] before,Action<string[],string[]> restore)
    {
        var targets=current.Select((id,i)=>RouteTransaction.Equal(id,applied[i]) ? before[i] : id).ToArray();
        if (!targets.SequenceEqual(current,StringComparer.OrdinalIgnoreCase)) restore(targets,current);
    }

    public void Restore(DecisionRecord action)
    {
        var applied = new[] { action.Target,action.Target,action.Target };
        if (action.Result != "prepared")
        {
            RoutePair(action.Before,applied,action.InputBefore,action.InputAfter);
            return;
        }
        // After interruption the capture half, or only some output roles, may have committed.
        var outputs = Outputs();
        var inputs = action.InputBefore == null ? null : Inputs();
        CheckInterrupted(outputs,action.Before,applied);
        if (inputs != null) CheckInterrupted(inputs,action.InputBefore,action.InputAfter);
        RoutePair(action.Before,outputs,action.InputBefore,inputs);
    }
    static void CheckInterrupted(string[] current,string[] before,string[] applied)
    {
        for (int i = 0; i < current.Length; i++)
            if (!RouteTransaction.Equal(current[i],before[i]) && !RouteTransaction.Equal(current[i],applied[i]))
                throw new InvalidOperationException("默认角色已变化，已保留当前选择");
    }
}
