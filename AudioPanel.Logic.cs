using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

// Device model of the panel: what is eligible, what is shown, and how a refresh reconciles with Windows.
internal sealed partial class AudioPanel
{
    static bool Same(string a, string b) { return String.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
    static bool ContainsId(IEnumerable<AudioItem> ports, string id) { return ports.Any(p => Same(p.Id, id)); }
    string NameFor(string id, int flow)
    {
        return NameFor(groups,id,flow);
    }
    static string NameFor(IEnumerable<SmartGroup> snapshot,string id,int flow)
    {
        var p=EndpointView.Find(snapshot,flow,id);
        return p==null && !String.IsNullOrEmpty(id) ? "暂时无法读取" : EndpointView.Name(p);
    }
    void SetStatus(string text, Tone tone)
    {
        if (status == null) return;
        status.Role = tone; status.Text = text;
        Describe(status,Theme.Measure(text,Theme.Face(this,status.Pt))>status.Width ? text : null);
        status.AccessibleName=text;
    }

    List<SmartGroup> stableGroups;
    bool incomplete;

    void AssessPresence(Snapshot snap,bool remember)
    {
        long now=clock.ElapsedMilliseconds;
        if (corrections==null || now>=nextPresenceHistory) {
            try { corrections=DevicePresence.Corrections(journal.Records()); }
            catch (Exception error) { corrections=new Dictionary<string,int>(); Fail("设备纠正记录暂不可读 · "+error.Message); }
            nextPresenceHistory=now+60000;
        }
        presence.Observe(snap.Groups,stableGroups ?? groups,snap.Signals.Audible,stableGroups!=null,remember,now,
            selectedUntil>now ? selectedPort : null,corrections);
    }

    void Apply(Snapshot snap, ScanReason reasons,long since)
    {
        busy = true;
        try
        {
            lastScanError = null;
            observed=snap.Signals;
            if (snap.Incomplete) {
                // Keep independently verified endpoints usable. A partial
                // read must not manufacture unplug events or train preferences.
                bool first=!incomplete;
                incomplete=true; pendingRoute=null; awaitingStay=null;
                if (!snap.Superseded) VerifyRecentSwitch(snap);
                AssessPresence(snap,false);
                groups=snap.Groups;
                expectedOutputs=snap.Outputs; expectedInputs=snap.Inputs;
                defaultOut=expectedOutputs[1]; defaultIn=expectedInputs[1];
                hasSnapshot=true;
                PresentEndpoints(); RefreshSmartSettings(); RefreshTuningPage();
                if (refreshing) EndRefresh();
                if (first || statusUntil==0) {
                    SetStatus("部分设备还在响应，正在重新检查。",Tone.Warn);
                    statusUntil=clock.ElapsedMilliseconds+5000;
                }
                return;
            }
            if (incomplete && status.Text=="部分设备还在响应，正在重新检查。") statusUntil=0;
            incomplete=false;
            if (stableGroups==null) RestoreQuietPeriod();
            CheckStay(snap);
            var previous=stableGroups ?? new List<SmartGroup>();
            bool established=stableGroups!=null;
            VerifyRecentSwitch(snap);
            ReconcileCallPins(snap);
            AssessPresence(snap,true);
            stableGroups=groups=snap.Groups;
            defaultOut = snap.Outputs[1]; defaultIn = snap.Inputs[1];
            var physical = groups.Where(g => !g.Virtual && g.Outputs.Any(DevicePresence.Available) &&
                (!g.Infrastructure || g.Outputs.Any(DevicePresence.Confirmed) || g.Kind == "显示器音频")).ToList();
            var added = new HashSet<string>(arrivals.Observe(physical.Select(g => g.Key)),StringComparer.OrdinalIgnoreCase);
            if (established)
            {
                // Bluetooth can expose HFP first, then add the stereo port to the existing group.
                foreach (var g in physical.Where(g => !added.Contains(g.Key)))
                {
                    var old = previous.FirstOrDefault(p => Same(p.Key,g.Key));
                    if (old == null) continue;
                    var port = g.Kind == "Bluetooth" ? SmartPolicy.StereoOutput(g,defaultOut) : SmartPolicy.Pick(g,0,defaultOut);
                    if (port != null && (!ContainsId(old.Outputs,port.Id) ||
                        g.SensedOutputs.Except(old.SensedOutputs,StringComparer.OrdinalIgnoreCase).Any()))
                        added.Add(g.Key);
                }
            }
            bool sceneChanged = scenes.Observe(snap.Signals.ObservedScene(scenes.Current),clock.ElapsedMilliseconds);
            bool topology = established && RecordConnections(previous,snap,reasons);
            if (sceneChanged) Activity("场景识别","",scenes.Current,"scene",snap);
            if (!topology && established && (!SameRoles(expectedOutputs,snap.Outputs) || !SameRoles(expectedInputs,snap.Inputs)))
            {
                quietUntil = clock.ElapsedMilliseconds + 30000;
                pendingRoute = null;
                if (!SameRoles(expectedOutputs,snap.Outputs))
                {
                    try { RecordChoice("Windows",defaultOut,expectedOutputs[1]); } catch (Exception e) { Fail(e.Message); }
                }
                else Activity("Windows",NameFor(defaultIn,1),"默认输入角色变化","input");
            }
            expectedOutputs = snap.Outputs; expectedInputs = snap.Inputs;
            if (topology || sceneChanged || SwitchGuard.Evaluate(snap.Signals).Blocked || clock.ElapsedMilliseconds >= offerUntil)
                pendingRoute = null;
            hasSnapshot = true;
            if (cycleOnReady) { cycleOnReady=false; BeginInvoke((Action)Cycle); }
            else if (!switching && cycleRead==null && preferNew && (added.Count > 0 || sceneChanged || topology))
                ConsiderRoute(snap,reasons,since,added.ToArray());
            if (snap.Notes.Count>0) {
                try { journal.AddRange(snap.Notes); }
                catch(Exception error) { Fail("切换记录 · "+error.Message); }
            }
            if (presets!=null && added.Count>0 && groups.Where(g=>added.Contains(g.Key)).Any(g=>
                g.Outputs.Any(p=>EqPreset.Match(presets,g.Name,p.Name,p.Bus)!=null))) rail.Badge(TunePageIndex,true);
            RefreshSmartSettings();
            try { ObserveComfort(); } catch (Exception e) { if (!EndpointUnavailable(e)) Fail(e.Message); }
            try { RefreshTuningPage(); } catch (Exception e) { Fail(e.Message); }
            PresentEndpoints();
            if (refreshing && (reasons & ScanReason.Refresh)!=0) {
                EndRefresh();
                if (statusUntil==0 || status.Role!=Tone.Bad)
                    Notify("检测到 "+ports[0].Count+" 路输出、"+ports[1].Count+" 路输入。");
            }
            if (statusUntil==0) SetStatus(hint,Tone.Muted);
        }
        finally { busy = false; }
    }

    string lastScanError;
    void ScanFailed(Exception e)
    {
        pendingRoute = null; awaitingStay=null;
        if (refreshing) EndRefresh();
        if (lastScanError != e.Message) Activity("设备扫描","",e.Message,"anomaly");
        lastScanError = e.Message;
        statusUntil = 0; SetStatus("设备状态暂时不可用 · " + e.Message, Tone.Warn); LocalSettings.Log(e.ToString());
    }

    // What a scan reads from Windows. It touches no window state, so it can be taken on any thread.
    sealed class Snapshot
    {
        public readonly List<DecisionRecord> Notes=new List<DecisionRecord>();
        public List<SmartGroup> Groups;
        public string[] Outputs, Inputs;
        public SceneSignals Signals;
        public long ScanStart,ScanEnd;
        public bool Incomplete,Superseded;
    }
    Snapshot TakeSnapshot(string[] changed=null)
    {
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        var snap = new Snapshot { ScanStart = start, Groups = changed==null ? audio.Scan() : audio.ScanChanged(changed), Outputs = audio.Outputs(), Inputs = audio.Inputs() };
        snap.Signals = audio.Context(snap.Groups,snap.Outputs,snap.Inputs);
        snap.ScanEnd = System.Diagnostics.Stopwatch.GetTimestamp();
        snap.Incomplete=AudioDiscovery.IsPartial(snap.Groups) || RouteTiming.Elapsed(start,snap.ScanEnd)>2500 ||
            (snap.Outputs[1]!=null && EndpointView.Find(snap.Groups,0,snap.Outputs[1])==null) ||
            (snap.Inputs[1]!=null && EndpointView.Find(snap.Groups,1,snap.Inputs[1])==null);
        if (snap.Incomplete) snap.Signals.Unknown=true;
        return snap;
    }
    long NextScanAt()
    {
        long due=discoverySchedule.Due;
        return incomplete || lastScanError!=null || awaitingStay==null ? due : Math.Min(due,stayFrom+30000);
    }

    // Reconciliation is by endpoint ID even if several Sonar/HDMI profiles
    // share the same adapter. Focus never changes the two fader targets.
    void PresentEndpoints()
    {
        bool relayout=false;
        for (int f=0;f<2;f++) {
            var rows=EndpointView.Rows(groups,f,SmartPolicy.Mode);
            var roles=f==0 ? expectedOutputs : expectedInputs;
            string id=f==0 ? defaultOut : defaultIn;
            string call=roles==null ? null : roles[2];
            var row=rows.FirstOrDefault(r=>Same(r.Port.Id,id));
            var comm=rows.FirstOrDefault(r=>Same(r.Port.Id,call));
            bool changed=!Same(chosen[f]==null ? null : chosen[f].Id,row==null ? null : row.Port.Id);
            if (ports[f].Count!=rows.Count) relayout=true;
            ports[f]=rows;
            chosen[f]=row==null ? null : row.Port;
            if (changed || row==null) {
                if (changed) levelRevision[f]++;
                volume[f].CancelDrag(); writers[f].Bind(row==null ? null : row.Port.Id);
                volume[f].Enabled=mute[f].Enabled=false;
                volume[f].Set(0); laneValue[f].Text="—"; unit[f].Visible=false;
                mutedState[f]=false; UpdateMute(f,false);
                meter[f].Reset();
            }
            string label=f==0 ? "输出" : "输入";
            string title=row==null ? (id==null ? "未指定"+label : "正在查找设备…") : row.Title;
            if (activeName[f].Text!=title) { activeName[f].Text=title; FitName(f); }
            activeName[f].AccessibleName="默认"+label+"，"+title;
            Describe(activeName[f],row!=null && (Theme.Measure(title,Theme.Face(this,14.5f,System.Drawing.FontStyle.Bold))>activeName[f].Width || title!=row.Port.Name) ? row.Port.Name : null);
            calls[f].Enabled=rows.Any(v=>v.Available);
            bool follow=comm!=null && FollowsDefault(f,roles);
            calls[f].Text=comm!=null ? (follow ? "跟随默认"+label : comm.Title) : (call==null ? "未指定" : "正在查找设备…");
            calls[f].AccessibleName="通话"+label+"，"+calls[f].Text;
            Describe(calls[f],follow ? "通话"+label+"随默认设备切换。当前使用 "+comm.Title : "已单独指定通话"+label+"。更改默认设备时保留。");
            listCount[f].Text=rows.Count+" 项";
            lists[f].Bind(rows,id,call,hasSnapshot);
        }
        if (quick!=null && !quick.IsDisposed) quick.Bind(ports,MainRoutes(),CallRoutes());
        string output=NameFor(defaultOut,0);
        string tip="桌面音频  "+output;
        tray.Text=tip.Length>62 ? tip.Substring(0,62) : tip;
        if (relayout) LayoutDevices(pages[0]);
        RefreshLevels();
    }

    void UpdateMute(int f,bool muted)
    {
        mutedState[f]=muted;
        mute[f].Symbol=f==0 ? (muted ? Mark.MuteSpeaker : Mark.Speaker) : (muted ? Mark.MuteMic : Mark.Mic);
        mute[f].Text=muted ? "取消静音" : "静音"; mute[f].On=muted;
        mute[f].AccessibleName=(f==0 ? "输出" : "输入")+"，"+mute[f].Text;
    }
    readonly long[] levelRevision=new long[2];
    bool readingLevels,repeatLevels;
    sealed class Reading { public int Level=-1; public bool? Muted; }
    Reading ReadLevel(string id)
    {
        var result=new Reading();
        if (id==null) return result;
        try { result.Level=audio.Level(id); }
        catch (Exception error) { if (!EndpointUnavailable(error)) throw; }
        try { result.Muted=audio.Muted(id); }
        catch (Exception error) { if (!EndpointUnavailable(error)) throw; }
        return result;
    }
    async void RefreshLevels()
    {
        // A slow driver can take longer than the polling interval. Only an
        // actual write or endpoint change invalidates an in-flight reading.
        if (readingLevels) { repeatLevels=true; return; }
        if (closing || IsDisposed || ((!PanelVisible || rail.Index!=0) && quick==null)) return;
        var revision=(long[])levelRevision.Clone();
        var ids=chosen.Select(p=>p==null ? null : p.Id).ToArray();
        readingLevels=true;
        try {
            var values=await Task.Run(()=>ids.Select(ReadLevel).ToArray());
            if (closing || IsDisposed) return;
            for (int f=0;f<2;f++) {
                if (revision[f]!=levelRevision[f]) { repeatLevels=true; continue; }
                if (ids[f]==null || chosen[f]==null || !Same(chosen[f].Id,ids[f]) || writers[f].Busy || volume[f].Dragging) continue;
                var value=values[f];
                bool ok=value.Level>=0;
                volume[f].Enabled=unit[f].Visible=ok;
                volume[f].Set(ok ? value.Level : 0);
                laneValue[f].Text=ok ? value.Level.ToString() : "—";
                mute[f].Enabled=value.Muted.HasValue && !writingMute[f];
                UpdateMute(f,value.Muted==true);
                if (quick!=null && !quick.IsDisposed) quick.Sync(f,value.Level,value.Muted,writingMute[f]);
                // Some class drivers expose policy switching but no volume
                // interface. Never disable a port just because these failed.
            }
        } catch (Exception error) { if (!closing && !IsDisposed) Fail("音量暂不可用。"+error.Message); }
        finally {
            readingLevels=false;
            if (repeatLevels && !closing && !IsDisposed) { repeatLevels=false; RefreshLevels(); }
        }
    }

    static bool EndpointUnavailable(Exception e)
    {
        return e is COMException || e is InvalidCastException || e is NotSupportedException || e is InvalidComObjectException || e is ArgumentException ||
            e is System.IO.FileNotFoundException || e is UnauthorizedAccessException;
    }

    // Peak is linear 0..1; the meter shows it on a 54 dB scale.
    long animateUntil;
    static float MeterScale(float value)
    {
        return value>.002f ? (float)((20.0*Math.Log10(value)+54.0)/54.0) : 0;
    }
    void FeedMeters()
    {
        float output,input;
        peakReader.Frame(chosen[0]!=null && !mutedState[0] ? chosen[0].Id : null,
            chosen[1]!=null && !mutedState[1] ? chosen[1].Id : null,out output,out input);
        meter[0].Feed(MeterScale(output));
        meter[1].Feed(MeterScale(input));
        long now=clock.ElapsedMilliseconds;
        if (output>.002f || input>.002f) animateUntil=now+1250;
        int interval=now<animateUntil ? 30 : 60;
        if (timer.Interval!=interval) timer.Interval=interval;
    }

    List<AudioItem> OutputCycle(string current)
    {
        return groups.Where(g => SmartPolicy.PrimaryForFlow(g,groups,0,current)).OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)
            .Where(g => SmartPolicy.Choices(g, 0, false).Count > 0).Select(g => SmartPolicy.Pick(g, 0, current)).Where(p => p != null).ToList();
    }
}
