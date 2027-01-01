using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

// Default selection, the tray and the hot key take exactly the same path.
// Never use the focused row (or a device group's preferred profile) as
// evidence that Windows has switched.
internal sealed partial class AudioPanel
{
    sealed class RouteRequest
    {
        public AudioItem Port;
        public RouteScope Scope;
        public string Name;
        public long Requested;
        public string[] Before,Target;
        public VolumeChange Landing;
        public bool CallOnly { get { return Scope==RouteScope.Calls || Scope==RouteScope.Follow; } }
    }
    readonly List<RouteRequest> switchQueue=new List<RouteRequest>();
    RouteRequest currentSwitch;
    bool switching,exitAfterSwitch;
    readonly long[] watchUntil=new long[2];
    readonly string[] verifyFrom=new string[2];
    readonly string[][] watchExpected=new string[2][];
    readonly RouteRequest[] awaitingReadback=new RouteRequest[2];
    long checkRolesAt=Int64.MaxValue;

    Task<string[]> cycleRead;
    int cycleSteps;
    async void Cycle()
    {
        if (!hasSnapshot) { cycleOnReady=true; bus.Publish(ScanReason.Refresh); return; }
        if (cycleRead!=null) { cycleSteps++; return; }
        Task<string[]> lookup=null;
        try {
            var pending=switchQueue.LastOrDefault(r=>r.Port.Flow==0 && !r.CallOnly);
            if (pending==null && currentSwitch!=null && currentSwitch.Port.Flow==0 && !currentSwitch.CallOnly)
                pending=currentSwitch;
            string id;
            int steps=1;
            if (pending!=null) id=pending.Port.Id;
            else {
                // Repeated keys advance from one fresh Windows snapshot. A
                // later explicit click cancels this lookup, including errors.
                cycleSteps=1;
                lookup=cycleRead=Task.Run(()=>ReadSwitchRoles(0));
                var actual=await lookup;
                if (closing || IsDisposed || cycleRead!=lookup) return;
                id=actual[1]; steps=cycleSteps;
            }
            var options=OutputCycle(id);
            if (options.Count==0) throw new InvalidOperationException("没有可轮换的输出。可在设备详情中设置用途。");
            int index=options.FindIndex(p=>Same(p.Id,id));
            if (options.Count==1 && index==0) { Notify("只有一个常用输出。打开设备面板可选其他输出。"); return; }
            SetDefault(options[(index+steps)%options.Count]);
        } catch (Exception e) {
            if (!closing && !IsDisposed && cycleRead==lookup) Fail(e.Message);
        } finally {
            if (cycleRead==lookup) cycleRead=null;
        }
    }

    static string RouteLabel(int flow,RouteScope scope)
    {
        return (scope==RouteScope.Calls || scope==RouteScope.Follow ? "通话" : "")+(flow==0 ? "输出" : "输入");
    }
    void SetDefault(AudioItem p) { RequestSwitch(p,RouteScope.Default); }
    void RequestSwitch(AudioItem p,RouteScope scope)
    {
        if (p==null || closing || IsDisposed) return;
        if (p.Flow==0 && (scope==RouteScope.Default || scope==RouteScope.All)) cycleRead=null;
        var row=ports[p.Flow].FirstOrDefault(v=>Same(v.Port.Id,p.Id));
        if (row==null || !row.Available) {
            Fail("这个设备已断开，正在刷新列表。");
            bus.Publish(ScanReason.Refresh); return;
        }
        if (tuningJob!=null) { Fail("请先按 Esc 停止播放或录音检查，再切换设备。"); return; }
        var request=new RouteRequest { Port=row.Port,Scope=scope,Name=row.Title,Requested=Stopwatch.GetTimestamp() };
        // Coalesce repeated picks for the same direction, preserving an
        // independent input pick or an explicit change of call device.
        switchQueue.RemoveAll(r=>r.Port.Flow==p.Flow && (r.Scope==scope || scope==RouteScope.All || (request.CallOnly && r.CallOnly)));
        switchQueue.Add(request);
        pendingRoute=null;
        quietUntil=clock.ElapsedMilliseconds+30000;
        if (!switching) RunSwitchQueue();
    }

    bool Superseded(RouteRequest request)
    {
        return switchQueue.Any(r=>r.Port.Flow==request.Port.Flow && (r.Scope==request.Scope || r.Scope==RouteScope.All || (request.CallOnly && r.CallOnly)));
    }

    async void RunSwitchQueue()
    {
        switching=true;
        actionRevision++;
        try {
            while (switchQueue.Count>0 && !closing && !IsDisposed) {
                var request=switchQueue[0]; switchQueue.RemoveAt(0);
                currentSwitch=request;
                int flow=request.Port.Flow;
                string label=RouteLabel(flow,request.Scope);
                try {
                    lists[flow].Pending=request.Port.Id;
                    if (quick!=null && !quick.IsDisposed) quick.Pending(flow,request.Port.Id);
                    SetStatus("正在切换"+label+"到 "+request.Name+"…",Tone.Ink);
                    if (quick!=null && !quick.IsDisposed) quick.Note("正在切换"+label+"…",Tone.Ink);
                    statusUntil=0;
                    await ChangeEndpoint(request);
                } catch(Exception error) {
                    if (closing || IsDisposed) return;
                    var text=label+"未能切到 "+request.Name+"。"+error.Message;
                    Activity("手动",request.Name,text,"failed");
                    Fail(text);
                } finally {
                    if (!IsDisposed) lists[flow].Pending=null;
                    if (quick!=null && !quick.IsDisposed) quick.Pending(flow,null);
                    currentSwitch=null;
                }
            }
        } finally {
            switching=false; actionRevision++;
            if (!closing && !IsDisposed && statusUntil==0) SetStatus(hint,Tone.Muted);
            if (!closing && !IsDisposed) {
                if (exitAfterSwitch) { closing=true; Close(); }
                else { bus.Publish(ScanReason.Refresh); PumpScanner(); }
            }
        }
    }

    async Task ChangeEndpoint(RouteRequest request)
    {
        AudioItem p=request.Port;
        int flow=p.Flow;
        string label=RouteLabel(flow,request.Scope);
        var scope=request.Scope;
        var before=await Task.Run(()=>ReadSwitchRoles(flow));
        if (closing || IsDisposed || Superseded(request)) return;
        // This fresh read may be the first successful observation of the
        // previous click. Reconcile its call pin before planning another.
        ResolveAwaiting(flow,before,null);
        var target=EndpointView.Targets(before,p.Id,scope,fixedCalls[flow]);
        request.Before=before;
        request.Target=target;
        if (scope==RouteScope.Follow) request.Name=NameFor(target[2],flow);
        if (SameRoles(before,target)) {
            if (flow==0) { defaultOut=before[1]; expectedOutputs=before; }
            else { defaultIn=before[1]; expectedInputs=before; }
            RememberCall(flow,scope,before,target);
            PresentEndpoints();
            Notify(scope==RouteScope.Follow ? label+"将跟随默认设备。" :
                scope==RouteScope.Calls ? label+"固定使用 "+request.Name+"。" :
                scope==RouteScope.All ? "默认与通话都使用 "+request.Name+"。" : request.Name+" 已是当前"+label+"。");
            return;
        }

        VolumeChange change=null;
        if (flow==0 && scope!=RouteScope.Follow) {
            var group=groups.FirstOrDefault(g=>ContainsId(g.Outputs,p.Id));
            bool protect=Headphones(group,p.Id);
            if (tuneEnabled || protect) {
                var guard=await Task.Run(()=>audio.RouteGuard(before));
                if (closing || IsDisposed || Superseded(request)) return;
                // A communications-only assignment must not change the
                // independent playback level, even with soft landing on.
                if (!request.CallOnly && tuneEnabled && !guard.Blocked && guard.Code!="virtual_monitor")
                    change=PrepareLanding(p.Id,before[1],Guid.NewGuid().ToString("N"),true);
                if (change==null && protect && !CheckUnattenuated(p.Id,before,guard.Reason,true)) {
                    Notify("已取消，输出和音量保持不变。"); return;
                }
            }
        }
        try {
            if (closing || IsDisposed || Superseded(request)) { AbortLanding(change,before); return; }
            await Task.Run(delegate {
                if (change!=null && (audio.Muted(p.Id) || audio.Level(p.Id)!=change.Next))
                    throw new InvalidOperationException("切换前音量已变化，已保留你的调整。");
                if (flow==0) audio.RouteOutputs(target,before);
                else audio.RouteInputs(target,before);
            });
        } catch { AbortLanding(change,before); throw; }
        if (closing || IsDisposed) return;

        // RouteTransaction has verified the commit on its own enumerator.
        // A fresh reader can still fail, or the driver may immediately
        // reassign the device. Neither case is a failed write to unwind.
        watchUntil[flow]=0;
        request.Landing=change;
        var actual=await Task.Run(()=>ConfirmRoute(flow,target,before));
        if (closing || IsDisposed) return;
        if (actual==null) {
            awaitingReadback[flow]=request;
            RecheckDelayed(request);
            string note="Windows 已接收更改，正在核对"+label+"。";
            SetStatus(note,Tone.Warn); statusUntil=clock.ElapsedMilliseconds+4500;
            if (quick!=null && !quick.IsDisposed) quick.Note(note,Tone.Warn);
            return;
        }
        if (!SameRoles(actual,target)) HandleReassignment(request,actual,null);
        else CommitSelection(request,false,false);
    }

    string[] ReadSwitchRoles(int flow)
    {
        for (int retry=0;;retry++) {
            try {
                var roles=flow==0 ? audio.Outputs() : audio.Inputs();
                // A role can be temporarily missing while an adapter starts.
                // Keep genuinely empty roles valid for the first assignment.
                if (retry>=2 || !roles.Any(String.IsNullOrEmpty)) return roles;
            } catch(System.Runtime.InteropServices.COMException e) {
                if (retry>=2 || !RouteTransaction.BusyRead(e)) throw;
            }
            System.Threading.Thread.Sleep(12*(retry+1));
        }
    }

    string[] ConfirmRoute(int flow,string[] target,string[] before)
    {
        for(int attempt=0;attempt<4;attempt++) {
            if (attempt!=0) System.Threading.Thread.Sleep(12*attempt);
            try {
                var observed=flow==0 ? audio.Outputs() : audio.Inputs();
                if (SameRoles(observed,target)) return observed;
                // A different endpoint is an independent change. A mixture
                // of old, absent and new defaults is not yet a verdict.
                if (observed.Where((id,r)=>!String.IsNullOrEmpty(id) &&
                    !Same(id,before[r]) && !Same(id,target[r])).Any()) return observed;
            } catch (Exception e) {
                if (!EndpointUnavailable(e) && !(e is InvalidOperationException)) throw;
            }
        }
        return null;
    }

    // Failed discovery of an unrelated adapter must never strand a fade
    // or lose a pinned call device. Retry only the roles, never a write.
    async void RecheckDelayed(RouteRequest request)
    {
        int flow=request.Port.Flow;
        for (int i=0;i<4;i++) {
            await Task.Delay(240<<i);
            if (closing || IsDisposed || awaitingReadback[flow]!=request) return;
            if (switching) continue;
            try {
                var actual=await Task.Run(()=>ReadSwitchRoles(flow));
                if (closing || IsDisposed || awaitingReadback[flow]!=request) return;
                if (switching) continue;
                ResolveAwaiting(flow,actual,null);
                PresentEndpoints();
                bus.Publish(ScanReason.Refresh);
                return;
            } catch(Exception e) {
                if (!closing && !IsDisposed && i==3 && awaitingReadback[flow]==request)
                    Fail("仍未能核实默认设备。"+e.Message);
            }
        }
    }

    void ResolveAwaiting(int flow,string[] actual,Snapshot snapshot)
    {
        var pending=awaitingReadback[flow];
        if (pending==null) return;
        awaitingReadback[flow]=null;
        if (SameRoles(actual,pending.Target)) CommitSelection(pending,true,snapshot==null ? incomplete : snapshot.Incomplete);
        else HandleReassignment(pending,actual,snapshot);
    }

    void HandleReassignment(RouteRequest request,string[] actual,Snapshot snapshot)
    {
        int flow=request.Port.Flow;
        if (SameRoles(actual,request.Before)) AbortLanding(request.Landing,request.Before);
        else if (flow==0 && !request.CallOnly && Same(actual[1],request.Target[1])) BeginFade(request.Landing);
        ReportReassignment(flow,request.Target,actual,snapshot==null ? groups : snapshot.Groups,snapshot);
    }

    void WatchSwitch(int flow,string from,string[] target)
    {
        watchExpected[flow]=(string[])target.Clone();
        watchUntil[flow]=clock.ElapsedMilliseconds+3500;
        verifyFrom[flow]=from;
        checkRolesAt=clock.ElapsedMilliseconds+650;
    }

    void CommitSelection(RouteRequest request,bool reconciled,bool partial)
    {
        var p=request.Port;
        int flow=p.Flow;
        var scope=request.Scope;
        var before=request.Before;
        var target=request.Target;
        string label=RouteLabel(flow,scope);
        long elapsed=RouteTiming.Elapsed(request.Requested,Stopwatch.GetTimestamp());
        quietUntil=clock.ElapsedMilliseconds+30000;
        if (flow==0) { defaultOut=target[1]; expectedOutputs=target; }
        else { defaultIn=target[1]; expectedInputs=target; }
        if (flow==0 && !request.CallOnly) BeginFade(request.Landing);
        RememberCall(flow,scope,before,target);
        WatchSwitch(flow,request.CallOnly ? null : before[1],target);
        if (!reconciled) PresentEndpoints();
        string result=scope==RouteScope.Follow ? label+"将跟随默认设备" :
            scope==RouteScope.Calls ? label+"固定使用 "+request.Name : label+"已切到 "+request.Name;
        if (scope==RouteScope.Default && !Same(target[1],target[2]))
            result+="，通话仍用 "+NameFor(target[2],flow);
        if (scope==RouteScope.All) result+="，通话也使用此设备";
        if (quick!=null || (Visible && WindowState!=FormWindowState.Minimized)) Notify(result+"。");
        else ShowRoute(request.Name,scope==RouteScope.Follow ? target[2] : p.Id,false,flow);
        try {
            if (!request.CallOnly && !partial) {
                var g=groups.FirstOrDefault(x=>ContainsId(flow==0 ? x.Outputs : x.Inputs,p.Id));
                if (g!=null && (flow==0 ? g.Outputs : g.Inputs).Count>1) SmartPolicy.Remember(g,flow,p.Id);
            }
        } catch(Exception e) { Fail("已切换，但无法保存端口偏好。"+e.Message); }
        try {
            if (flow==0 && !request.CallOnly && partial) {
                var record=DecisionRecord.Create("手动",request.Name,"已确认默认输出。设备信息不完整，未计入偏好。","manual");
                record.Scene=scenes.Current; record.LatencyMs=elapsed; record.ObservedSeconds=0; record.Target=p.Id;
                awaitingStay=null; journal.Add(record);
            }
            else if (flow==0 && !request.CallOnly) RecordChoice("手动",p.Id,before[1],elapsed);
            else {
                var record=DecisionRecord.Create("手动",request.Name,result,flow==0 ? "role" : "input");
                record.Scene=scenes.Current; record.LatencyMs=elapsed;
                journal.Add(record);
            }
        } catch(Exception e) { Fail("已切换，但无法写入记录。"+e.Message); }
    }

    void ReportReassignment(int flow,string[] expected,string[] actual,IEnumerable<SmartGroup> inventory,Snapshot snapshot)
    {
        int role=Same(expected[1],actual[1]) ? Same(expected[2],actual[2]) ? 0 : 2 : 1;
        string kind=role==2 ? "通话" : role==0 ? "系统" : "默认";
        string name=NameFor(inventory,actual[role],flow);
        string text="Windows 的"+kind+(flow==0 ? "输出" : "输入")+"又变为 "+name+"。请检查其他音频软件。";
        Fail(text);
        Activity("Windows",name,text,"anomaly",snapshot!=null && snapshot.Incomplete ? null : snapshot);
    }

    // Some vendor apps reassign defaults after the initial write. Report
    // their final state without starting a fight over the system policy.
    void VerifyRecentSwitch(Snapshot snap)
    {
        long now=clock.ElapsedMilliseconds;
        for (int f=0;f<2;f++) {
            var actual=f==0 ? snap.Outputs : snap.Inputs;
            ResolveAwaiting(f,actual,snap);
            if (watchUntil[f]<=now) continue;
            var expected=watchExpected[f];
            if (!SameRoles(actual,expected)) {
                watchUntil[f]=0;
                ReportReassignment(f,expected,actual,snap.Groups,snap);
            } else if (f==0 && now>=watchUntil[f]-2600 && !String.IsNullOrEmpty(verifyFrom[f]) &&
                !Same(verifyFrom[f],actual[1]) && snap.Signals.Audible.Contains(verifyFrom[f])) {
                string previous=NameFor(snap.Groups,verifyFrom[f],f);
                verifyFrom[f]=null;
                string notice=previous+" 仍有声音。请在音量混合器中检查应用的输出。";
                SetStatus(notice,Tone.Warn);
                if (quick!=null && !quick.IsDisposed) quick.Note(notice,Tone.Warn);
                else if (!PanelVisible) tray.ShowBalloonTip(3500,"桌面音频",notice,ToolTipIcon.Info);
                statusUntil=now+7500;
            }
        }
    }
}
