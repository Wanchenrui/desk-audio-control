using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

internal sealed partial class AudioPanel
{
    readonly SceneTracker scenes = new SceneTracker(
        ReadNumber("SceneConfirmMs",5000,0,60000),ReadNumber("SceneDwellMs",15000,0,300000));
    string[] expectedOutputs, expectedInputs;
    DecisionRecord pendingRoute,awaitingStay;
    long stayFrom;
    void TrackChoice(DecisionRecord row)
    {
        awaitingStay=null;
        row.ObservedSeconds=0;
        journal.Add(row);
        awaitingStay=row; stayFrom=clock.ElapsedMilliseconds;
    }
    void CheckStay(Snapshot snap)
    {
        var row=awaitingStay;
        if (row==null) return;
        long elapsed=clock.ElapsedMilliseconds-stayFrom;
        if (!Same(row.Target,snap.Outputs[1]) || elapsed>60000) { awaitingStay=null; return; }
        if (elapsed<30000) return;
        awaitingStay=null;
        try { journal.ConfirmStay(row.Id,(int)(elapsed/1000)); }
        catch (Exception e) { Fail("未记录设备停留时长 · "+e.Message); }
    }
    long offerUntil;
    bool virtualOffers=LocalSettings.Get("VirtualOffers")=="1";
    int sensitivity = ReadNumber("RouteSensitivity",50,0,100);
    int autonomy = ReadNumber("RouteAutonomy",-1,-1,3);

    static int ReadNumber(string key,int fallback,int min,int max)
    {
        int n;
        return Int32.TryParse(LocalSettings.Get(key),out n) && n >= min && n <= max ? n : fallback;
    }
    static bool SameRoles(string[] a,string[] b)
    {
        return a != null && b != null && a.SequenceEqual(b,StringComparer.OrdinalIgnoreCase);
    }
    // Windows reports IDs, not whether the user wants calls to follow.
    // Persist an explicit pin so visiting the call device temporarily
    // cannot silently merge independent routes on the next switch.
    readonly string[] fixedCalls={LocalSettings.Get("FixedCall/0"),LocalSettings.Get("FixedCall/1")};
    bool FollowsDefault(int flow,string[] roles)
    {
        return roles!=null && roles[1]!=null && Same(roles[1],roles[2]) && !Same(roles[2],fixedCalls[flow]);
    }
    void SetCallPin(int flow,string id)
    {
        if (Same(fixedCalls[flow],id)) return;
        fixedCalls[flow]=id;
        try { LocalSettings.Put("FixedCall/"+flow,id); }
        catch (Exception error) { Fail("这次通话设置仅本次运行有效。"+error.Message); }
    }
    void RememberCall(int flow,RouteScope scope,string[] before,string[] applied)
    {
        if (scope==RouteScope.Calls) SetCallPin(flow,applied[2]);
        else if (scope!=RouteScope.Default) SetCallPin(flow,null);
        else if (Same(applied[1],applied[2]) && applied[2]!=null && Same(before[2],applied[2]) && !Same(before[1],before[2]))
            SetCallPin(flow,applied[2]);
        else if (fixedCalls[flow]!=null && !Same(fixedCalls[flow],applied[2])) SetCallPin(flow,null);
    }
    void ReconcileCallPins(Snapshot snapshot)
    {
        for(int flow=0;flow<2;flow++) {
            var roles=flow==0 ? snapshot.Outputs : snapshot.Inputs;
            if (fixedCalls[flow]!=null && roles[2]!=null && !Same(roles[2],fixedCalls[flow])) SetCallPin(flow,null);
        }
    }
    static string[] Three(string id) { return new[] { id,id,id }; }

    void Activity(string source,string devices,string reason,string result,Snapshot batch=null)
    {
        var entry = DecisionRecord.Create(source,devices,reason,result);
        entry.Scene = scenes.Current;
        if (batch!=null) { batch.Notes.Add(entry); return; }
        try { journal.Add(entry); } catch (Exception error) { Fail("切换记录 · " + error.Message); }
    }

    static Dictionary<string,string> Connections(List<SmartGroup> devices)
    {
        var result = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in devices)
        {
            foreach (var p in g.Outputs.Concat(g.Inputs).Where(DevicePresence.Available)) result[p.Id] = g.Name + (p.Flow == 0 ? " · 播放" : " · 录音");
            foreach (var id in g.SensedOutputs.Concat(g.SensedInputs)) result["jack:" + id] = g.Name + " · 插孔";
        }
        return result;
    }
    bool RecordConnections(List<SmartGroup> previous,Snapshot snap,ScanReason reasons)
    {
        var old = Connections(previous);
        var next = Connections(snap.Groups);
        var added = next.Where(p => !old.ContainsKey(p.Key)).Select(p => p.Value).Distinct().ToArray();
        var removed = old.Where(p => !next.ContainsKey(p.Key)).Select(p => p.Value).Distinct().ToArray();
        if (removed.Length > 0) Activity(reasons.ToString(),String.Join("、",removed),"端口或插头已断开","removed",snap);
        if (added.Length > 0) Activity(reasons.ToString(),String.Join("、",added),"检测到端口或插头","connected",snap);
        return added.Length + removed.Length != 0;
    }

    void RestoreQuietPeriod()
    {
        try
        {
            var last = journal.Records().LastOrDefault(r => !r.Imported &&
                (r.Result == "applied" || r.Result == "prepared" || r.Result == "undone" || r.Result == "manual" || r.Result == "input"));
            if (last == null) return;
            long remaining = 30000 - (long)(DateTime.UtcNow - last.Utc.ToUniversalTime()).TotalMilliseconds;
            quietUntil = Math.Max(quietUntil,clock.ElapsedMilliseconds + Math.Max(0,Math.Min(30000,remaining)));
        }
        catch (Exception error) { Fail(error.Message); }
    }

    void RecordChoice(string source,string id,string previous,long? latency=null)
    {
        selectedPort=id; selectedUntil=clock.ElapsedMilliseconds+30000;
        var g = groups.FirstOrDefault(x => ContainsId(x.Outputs,id));
        var last = journal.LatestUndo();
        if (last != null && last.DeviceKey != null && Same(last.Target,previous) && !Same(last.Target,id))
        {
            var correction = DecisionRecord.Create(source,last.Candidates,"已改选其他输出","corrected");
            correction.Scene = last.Scene; correction.DeviceKey = last.DeviceKey; correction.Related = last.Id;
            journal.Add(correction);
        }
        if (Same(previous,id)) { Activity(source,g==null ? "默认输出" : g.Name,"仅默认角色变化，未计入偏好","role"); return; }
        var row = DecisionRecord.Create(source,g == null ? "默认输出" : NameFor(id,0),"默认输出已更改","manual");
        row.LatencyMs=latency;
        row.DeviceKey = g == null ? null : g.Key; row.Scene = scenes.Current;
        row.Target=id;
        TrackChoice(row);
    }
    RouteCandidate[] Candidates(Snapshot snap,List<DecisionRecord> history,string[] added)
    {
        var candidates = new List<RouteCandidate>();
        var choices = new ChoiceHistory(history,DateTime.UtcNow);
        string current=snap.Outputs[1];
        foreach (var g in snap.Groups.Where(g => !g.Virtual && SmartPolicy.PrimaryForFlow(g,snap.Groups,0,current)))
        {
            var bt = g.Kind == "Bluetooth";
            var pick = bt ? SmartPolicy.StereoOutput(g,current) : SmartPolicy.Pick(g,0,current);
            if (pick == null) continue;
            string mode = SmartPolicy.Mode(g);
            int form;
            if (!g.Forms.TryGetValue(pick.Id,out form)) form = -1;
            bool infer = mode == "auto" || mode == "show";
            var trust = RouteTrust.From(choices,g.Key,scenes.Current);
            var feedback=RouteFeedback.From(choices,g.Key,scenes.Current);
            candidates.Add(new RouteCandidate { Id = pick.Id, Key = g.Key, Name = g.Name,
                Headphones = mode == "headphones" || mode == "duplex" || (infer && (form == 3 || form == 5)),
                Speaker = mode == "speaker" || (infer && form == 1), Stereo = pick.Channels >= 2,
                RestoreStereo = bt && g.Outputs.Any(p => Same(p.Id,current) && (SmartPolicy.HandsFree(p) || p.Channels == 1)),
                Kept=feedback.Kept,Corrected=feedback.Corrected,FeedbackOffset=feedback.Offset,
                Preference = trust.Preference, Recent = added.Contains(g.Key,StringComparer.OrdinalIgnoreCase),
                Presence = pick.Presence==null ? null : pick.Presence.State+" · "+pick.Presence.Reason,
                Level = Math.Min(pick.Presence==null ? 1 : pick.Presence.MaxLevel,autonomy < 0 ? trust.Level : autonomy) });
        }
        return candidates.ToArray();
    }

    string IndependentMic(Snapshot snap)
    {
        var suitable = new List<AudioItem>();
        foreach (var g in snap.Groups.Where(g => !g.Virtual && g.Kind != "Bluetooth" && SmartPolicy.PrimaryForFlow(g,snap.Groups,1,snap.Inputs[1])))
        {
            var p = SmartPolicy.Pick(g,1,snap.Inputs[1]);
            if (p == null) continue;
            int form;
            if (SmartPolicy.Mode(g) == "microphone" || (g.Forms.TryGetValue(p.Id,out form) && form == 4))
                suitable.Add(p);
        }
        var existing = suitable.FirstOrDefault(p => snap.Inputs.Contains(p.Id,StringComparer.OrdinalIgnoreCase));
        return existing != null ? existing.Id : suitable.Count == 1 ? suitable[0].Id : null;
    }
    DecisionRecord PlanRoute(Snapshot snap,string source,string[] added,long since)
    {
        var guard = SwitchGuard.Evaluate(snap.Signals);
        var evidence = new SwitchEvidence { ModelVersion=2,
            PresenceEvidence=snap.Groups.Where(g=>!g.Virtual).SelectMany(g=>g.Outputs.Where(p=>p.Presence!=null)
                .Select(p=>p.Name+" · "+p.Presence.State+" · "+p.Presence.Reason)).ToArray(), DefaultOutput = snap.Outputs[1], Scene = scenes.Current, Sessions = snap.Signals.Sessions,
            Ranked = Candidates(snap,journal.Records(),added), Sensitivity = sensitivity, Guard = tuningJob!=null ? "正在进行声音调优" : guard.Blocked ? guard.Reason : null,
            GuardCode = tuningJob!=null ? "tuning" : guard.Code, ConfirmationReason = guard.MaxLevel==1 ? guard.Reason : null,
            Quiet = clock.ElapsedMilliseconds < quietUntil, CanRestore = snap.Outputs.All(v => !String.IsNullOrEmpty(v)) };
        if (guard.Code=="virtual_monitor" && !virtualOffers && evidence.Guard==null) {
            evidence.Guard="虚拟输入有系统会话，默认保留当前设备";
            evidence.ConfirmationReason=null;
        }
        if (guard.MaxLevel==1) foreach (var candidate in evidence.Ranked) candidate.Level=Math.Min(1,candidate.Level);
        var best = evidence.Winner();
        string[] inputs = null;
        if (best != null && evidence.Guard == null)
        {
            var g = snap.Groups.First(x => Same(x.Key,best.Key));
            var runner=evidence.Ranked.Where(c=>c!=best && !Same(c.Id,evidence.DefaultOutput))
                .OrderByDescending(c=>c.Score(evidence)).FirstOrDefault();
            if (runner!=null && best.Score(evidence)-runner.Score(evidence)<6 && best.Level>1) {
                best.Level=1; evidence.ConfirmationReason="与 "+runner.Name+" 得分接近，请确认";
            }
            if ((!tuneEnabled || guard.Code=="virtual_monitor") && HighLevel(best.Id,evidence.DefaultOutput,g)>0) {
                best.Level=Math.Min(1,best.Level);
                evidence.ConfirmationReason="耳机音量较高，请确认后切换"+(guard.Reason==null ? "" : " · "+guard.Reason);
            }
            if (g.Kind == "Bluetooth" && snap.Inputs.Any(id => ContainsId(g.Inputs,id)))
            {
                try
                {
                    if (guard.Code=="virtual_monitor") throw new InvalidOperationException("虚拟输入正在使用，保留现有蓝牙话筒角色");
                    if (ContainsId(g.Inputs,snap.Inputs[2]) && !FollowsDefault(1,snap.Inputs))
                        throw new InvalidOperationException("通话已单独指定蓝牙麦克风，保留当前设备");
                    inputs = BluetoothPlan.InputTargets(g,snap.Inputs,IndependentMic(snap));
                    evidence.PairCurrentInput = inputs != null;
                    if (inputs!=null) {
                        var mic=snap.Groups.SelectMany(x=>x.Inputs).FirstOrDefault(p=>inputs.Where((v,i)=>!Same(v,snap.Inputs[i])).Any(v=>Same(v,p.Id)));
                        if (mic!=null && mic.Presence!=null && mic.Presence.MaxLevel<2 && !snap.Inputs.Any(v=>Same(v,mic.Id))) {
                            best.Level=Math.Min(best.Level,mic.Presence.MaxLevel);
                            evidence.ConfirmationReason="独立话筒 · "+mic.Presence.Reason;
                        }
                    }
                }
                catch (InvalidOperationException error) { evidence.Guard = error.Message; evidence.GuardCode = "bluetooth_pair"; }
            }
        }
        string skip = evidence.SkipReason();
        string reason = evidence.Explain();
        if (inputs != null) reason += " · 配对独立话筒 " + NameFor(snap.Groups,inputs.Where((v,i) => !Same(snap.Inputs[i],v)).First(),1);
        string result = skip != null ? "skipped" : best.Level == 0 ? "hint" : best.Level == 1 ? "offer" : "prepared";
        var row = DecisionRecord.Create(source,String.Join("、",evidence.Ranked.Select(p => p.Name)),reason,result);
        row.Scene = scenes.Current; row.Evidence = evidence; row.ReasonCode = evidence.SkipCode() ?? guard.Code;
        row.Timing = new RouteTiming { ScanStartMs = RouteTiming.Elapsed(since,snap.ScanStart),
            ScanEndMs = RouteTiming.Elapsed(since,snap.ScanEnd), DecisionMs = RouteTiming.Elapsed(since,Stopwatch.GetTimestamp()) };
        if (best != null) { row.Target = best.Id; row.DeviceKey = best.Key; }
        if (skip != null) return row;
        row.Before = snap.Outputs;
        row.After = EndpointView.Targets(row.Before,row.Target,RouteScope.Default,fixedCalls[0]);
        row.InputBefore = inputs == null ? null : snap.Inputs;
        row.InputAfter = inputs;
        return row;
    }
    void ConsiderRoute(Snapshot snap,ScanReason reasons,long since,string[] added)
    {
        try
        {
            var row = PlanRoute(snap,reasons.ToString(),added,since);
            lastDecision=row.Reason;
            // Commit related activity and the intent atomically before touching Windows.
            journal.AddRange(snap.Notes.Concat(new[]{row}));
            snap.Notes.Clear();
            if (row.Result=="skipped") return;
            var best = row.Evidence.Winner();
            if (best.Level < 2)
            {
                if (best.Level == 1)
                {
                    pendingRoute = row; offerUntil = clock.ElapsedMilliseconds + 60000;
                    if (!RouteOverlay.FullScreen())
                    {
                        if (overlay != null) overlay.Dispose();
                        overlay = new RouteOverlay("建议 · " + best.Name,-1,() => Act(delegate {
                            if (pendingRoute != row) throw new InvalidOperationException("建议已过期");
                            AcceptOffer();
                        }),"执行");
                        overlay.Display(); return;
                    }
                }
                string text = "建议切换至 " + best.Name + (best.Level == 1 ? " · 可在设置或托盘执行" : "");
                Notify(text);
                if (Visible && rail.Index != 0) tray.ShowBalloonTip(3500,"桌面音频",text,System.Windows.Forms.ToolTipIcon.Info);
                return;
            }
            ExecuteRoute(row,snap.Inputs,since);
        }
        catch (Exception e) { Fail("智能切换 · " + e.Message); }
    }

    void AcceptOffer()
    {
        cycleRead=null;
        if (switching) throw new InvalidOperationException("请等当前设备切换完成。");
        var offer = pendingRoute;
        pendingRoute = null;
        RefreshSmartSettings();
        if (!preferNew || offer == null || clock.ElapsedMilliseconds >= offerUntil || offer.Scene != scenes.Current)
            throw new InvalidOperationException("建议已过期");
        // Re-enumerate for a delayed click, including endpoint roles and preference edits.
        long since = Stopwatch.GetTimestamp();
        var snap = TakeSnapshot();
        AssessPresence(snap,false);
        var connected = new HashSet<string>(Connections(groups).Keys,StringComparer.OrdinalIgnoreCase);
        string mismatch = null;
        if (!connected.SetEquals(Connections(snap.Groups).Keys) || !SameRoles(offer.Before,snap.Outputs) ||
            !SameRoles(expectedInputs,snap.Inputs) || snap.Signals.ObservedScene(scenes.Current) != offer.Scene)
            mismatch = "设备或场景已经变化";
        var recent = offer.Evidence.Ranked.Where(p => p.Recent).Select(p => p.Key).ToArray();
        var row=PlanRoute(snap,"执行建议",recent,since);
        if (mismatch == null && (row.Evidence.GuardCode!=offer.Evidence.GuardCode || row.Result != "offer" || !Same(row.Target,offer.Target) ||
            !(row.InputAfter == null && offer.InputAfter == null || SameRoles(row.InputAfter,offer.InputAfter))))
            mismatch = row.Evidence.SkipReason() ?? "当前建议已变化";
        row.Related = offer.Id;
        if (mismatch != null)
        {
            row.Result = "skipped"; row.ReasonCode = row.Evidence.GuardCode = "stale_offer"; row.Evidence.Guard = mismatch; row.Reason = row.Evidence.Explain();
            journal.Add(row); throw new InvalidOperationException(mismatch);
        }
        row.Result = "prepared";
        journal.Add(row);
        ExecuteRoute(row,snap.Inputs,since);
    }
    bool CheckIntent(DecisionRecord intent,string[] inputRoles,bool confirmed,VolumeChange landing)
    {
        var roles=audio.Outputs();
        var guard=audio.RouteGuard(roles);
        string code=null,reason=null;
        if (guard.Blocked || (guard.MaxLevel==1 && !confirmed)) { code=guard.Code; reason=guard.Reason; }
        else if (guard.Code=="virtual_monitor" && (!virtualOffers || intent.Evidence.GuardCode!=guard.Code || intent.InputAfter!=null || landing!=null)) {
            code=guard.Code; reason=guard.Reason;
        }
        else if (!SameRoles(intent.Before,roles) || !SameRoles(inputRoles,audio.Inputs())) {
            code="route_changed"; reason="默认角色已经改变";
        } else if (landing!=null && (audio.Level(intent.Target)!=landing.Next || audio.Muted(intent.Target))) {
            code="volume_changed"; reason="预调期间音量或静音状态已变化";
        } else if (clock.ElapsedMilliseconds<quietUntil) { code="quiet_period"; reason="处于静默期"; }
        if (reason==null) return true;
        AbortLanding(landing,intent.Before);
        intent.Evidence.Guard=reason; intent.Evidence.GuardCode=code;
        var skipped=DecisionRecord.Create(intent.Source,intent.Candidates,intent.Evidence.Explain(),"skipped");
        skipped.ReasonCode=code; skipped.Scene=intent.Scene; skipped.Related=intent.Id;
        skipped.Evidence=intent.Evidence; skipped.Timing=intent.Timing; journal.Add(skipped);
        return false;
    }
    void ExecuteRoute(DecisionRecord intent,string[] inputRoles,long since)
    {
        var targets = intent.After ?? Three(intent.Target);
        bool writing = false;
        VolumeChange volumeChange=null;
        try
        {
            bool confirmed = intent.Source == "执行建议";
            if (!CheckIntent(intent,inputRoles,confirmed,null)) return;
            if (intent.Evidence.GuardCode!="virtual_monitor")
                volumeChange=PrepareLanding(intent.Target,intent.Before[1],intent.Id,confirmed);
            if (volumeChange==null && !CheckUnattenuated(intent.Target,intent.Before,intent.Evidence.ConfirmationReason,confirmed)) {
                var cancel=DecisionRecord.Create(intent.Source,intent.Candidates,"耳机音量较高，已保留当前输出","skipped");
                cancel.Related=intent.Id; cancel.Scene=intent.Scene; cancel.ReasonCode="high_level"; cancel.Timing=intent.Timing;
                journal.Add(cancel); Notify(cancel.Reason); return;
            }
            if (!CheckIntent(intent,inputRoles,confirmed,volumeChange)) return;
            writing = true;
            audio.OutputWritesComplete = () => intent.Timing.WriteMs = RouteTiming.Elapsed(since,Stopwatch.GetTimestamp());
            try {
                audio.RoutePair(targets,intent.Before,intent.InputAfter,intent.InputBefore);
                intent.Timing.ReadbackMs = RouteTiming.Elapsed(since,Stopwatch.GetTimestamp());
            } finally { audio.OutputWritesComplete = null; }
        }
        catch (Exception e)
        {
            AbortLanding(volumeChange,intent.Before);
            var failure = DecisionRecord.Create(intent.Source,intent.Candidates,e.Message,"failed");
            bool restored = !writing;
            if (writing)
            {
                try { restored = SameRoles(intent.Before,audio.Outputs()) &&
                    (intent.InputBefore == null || SameRoles(intent.InputBefore,audio.Inputs())); }
                catch (Exception) { }
            }
            if (restored) failure.Related = intent.Id; // Keep interrupted intents available for guarded recovery.
            failure.Timing = intent.Timing; failure.Scene = intent.Scene; journal.Add(failure); throw;
        }
        actionRevision++; pendingRoute = null;
        defaultOut = intent.Target; expectedOutputs = targets;
        RememberCall(0,RouteScope.Default,intent.Before,targets);
        WatchSwitch(0,intent.Before[1],targets);
        if (intent.InputAfter!=null) {
            expectedInputs=intent.InputAfter; defaultIn=expectedInputs[1];
            RememberCall(1,RouteScope.Default,intent.InputBefore,intent.InputAfter);
            WatchSwitch(1,null,intent.InputAfter);
        }
        quietUntil = clock.ElapsedMilliseconds + 30000;
        var done = DecisionRecord.Create(intent.Source,intent.Candidates,intent.Reason,"applied");
        if (volumeChange!=null) done.Reason+=" · "+volumeChange.Plan.Reason+"，目标 "+volumeChange.Plan.Target+"%";
        done.Timing = intent.Timing; done.LatencyMs = intent.Timing.ReadbackMs;
        done.Related = intent.Id; done.Target = intent.Target; done.DeviceKey = intent.DeviceKey; done.Scene = intent.Scene;
        done.Before = intent.Before; done.After = targets; done.InputBefore = intent.InputBefore; done.InputAfter = intent.InputAfter; done.Evidence = intent.Evidence;
        BeginFade(volumeChange);
        TrackChoice(done);
        var best = done.Evidence.Winner();
        if (best.Level != 3) ShowRoute(NameFor(done.Target,0),done.Target,true);
    }
}
