using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

public static class DiscoveryTest {
    static void Check(bool ok,string label) {
        if(!ok)throw new Exception(label);
        Console.WriteLine("PASS " + label);
    }
    static AudioDiscovery.Evidence R(string id,int flow,int form,string parent,string root,string container,string serial,string name) {
        return new AudioDiscovery.Evidence{Item=new AudioItem{Id=id,Name=name,Bus=name,Flow=flow,State=1},Parent=parent,
            UsbDevice=root,Container=container,Serial=serial,Adapter=name,Form=form};
    }
    static void Recovery()
    {
        Check(AudioDiscovery.CombineName("  耳机 ","  DAC   ")=="耳机 (DAC)" &&
            AudioDiscovery.CombineName(null,"DAC")=="DAC" && AudioDiscovery.CombineName("DAC","dac")=="DAC" &&
            AudioDiscovery.CombineName(" "," ")==null,"cached port names preserve the adapter without empty or repeated components");
        int warnings=0;
        Func<uint,AudioItem> inspect=n=>{
            if (n==2) throw new COMException("stale item");
            return new AudioItem { Id=n.ToString(), State=new[]{2,1,4,8,4,0,3,16}[n] };
        };
        var dormant=AudioCore.CollectInactive(8,inspect,()=>warnings++);
        Check(warnings==1 && dormant.Select(p=>p.State).SequenceEqual(new[]{2,8,4}),
            "inactive inspection accepts only disabled, unplugged and absent items, not newly active ones");
        Check(AudioCore.CollectActive(8,inspect,()=>warnings++).Single().Id=="1" && warnings==2,
            "a read-only inspection cannot leak inactive endpoints into active inventory");
        // All three stages are synthetic. No MMDevice registration, settings or device writes.
        var active=new List<AudioItem> {
            new AudioItem { Id="A", Flow=0, Name="A", State=1 },
            new AudioItem { Id="B", Flow=0, Name="B", State=1 },
            new AudioItem { Id="C", Flow=1, Name="C", State=1 }
        };
        string broken=null, denied=null, fault=null;
        bool inputDown=false, renamed=false;
        int lists=0, reads=0;
        var cache=new AudioDiscovery.Cache((flow,incomplete)=>{
            lists++;
            if (flow==1 && inputDown) throw new COMException("capture collection unavailable");
            var items=active.Where(p=>p.Flow==flow).ToArray();
            return AudioCore.CollectActive((uint)items.Length,n=>{
                if (items[n].Id==fault) throw new COMException("unreadable device");
                return items[n].Copy();
            },incomplete);
        },(id,incomplete)=>{
            reads++;
            if (id==broken) throw new COMException("endpoint not ready");
            var item=active.FirstOrDefault(p=>String.Equals(p.Id,id,StringComparison.OrdinalIgnoreCase));
            if (item==null || item.State!=1) return null;
            var copy=item.Copy();
            if (renamed) copy.Name+=" changed";
            return copy;
        },item=>{
            if (item.Id==denied) throw new UnauthorizedAccessException("registry denied");
            return new AudioDiscovery.Evidence {
                Item=item, Parent=item.Id=="A" ? @"USB\VID_A001&PID_0001\one" : @"USB\VID_A002&PID_0002\two",
                Adapter=item.Name, Form=1
            };
        });
        Func<List<SmartGroup>,string> ids=groups=>String.Join("",groups.SelectMany(g=>g.Outputs.Concat(g.Inputs))
            .Select(p=>p.Id).OrderBy(id=>id));
        var initial=cache.Read(null);
        Check(!AudioDiscovery.IsPartial(initial) && ids(initial)=="ABC","healthy inventory includes playback and capture");
        initial[0].Outputs.First().Name="private copy";
        renamed=true;
        var update=cache.Read(new[]{"b","B"});
        Check(lists==2 && reads==2 && update.SelectMany(g=>g.Inputs).Single().Name=="C changed" &&
            update.SelectMany(g=>g.Outputs).All(p=>p.Name!="private copy"),
            "incremental refresh includes siblings exactly once and keeps snapshots independent");
        renamed=false;
        active.Add(new AudioItem { Id="D", Flow=0, Name="D", State=1 });
        active.Add(new AudioItem { Id="E", Flow=1, Name="E", State=1 });
        var added=cache.Read(new[]{"D"});
        Check(lists==4 && ids(added)=="ABCDE","one unknown endpoint reconciles an unannounced companion");
        inputDown=true;
        var noList=cache.Read(null);
        Check(AudioDiscovery.IsPartial(noList) && ids(noList)=="ABCDE",
            "a failed capture enumeration keeps playable outputs and directly verified known inputs");
        active.RemoveAll(p=>p.Id=="C");
        var removed=cache.Read(null);
        Check(AudioDiscovery.IsPartial(removed) && ids(removed)=="ABDE",
            "an endpoint not active on direct read is never kept as a ghost during a collection failure");
        inputDown=false;
        var fixedList=cache.Read(null);
        Check(!AudioDiscovery.IsPartial(fixedList) && ids(fixedList)=="ABDE","a healthy full scan clears a partial result");
        fault=broken="B";
        var unreadable=cache.Read(null);
        Check(AudioDiscovery.IsPartial(unreadable) && ids(unreadable)=="ADE",
            "a broken item cannot suppress later devices or the opposite direction");
        fault=broken=null;
        Check(ids(cache.Read(new[]{"A"}))=="ABDE","after an incomplete scan even an unrelated event repairs the inventory");
        denied="B";
        var metadata=cache.Read(null);
        Check(AudioDiscovery.IsPartial(metadata) && ids(metadata)=="ABDE" &&
            metadata.SelectMany(g=>g.Outputs).Single(p=>p.Id=="B").Name=="B",
            "a denied optional registry read keeps the Windows endpoint visible but reports uncertainty");
        denied=null;
        cache.Read(null);
        broken="B";
        var fallback=cache.Read(new[]{"B"});
        Check(ids(fallback)=="ABDE" && !AudioDiscovery.IsPartial(fallback),
            "a failed incremental lookup retries a full inventory before reporting loss");
        broken=null;
        active[1].State=2;
        Check(ids(cache.Read(null))=="ADE","disabled devices never appear as active");
        active.Add(new AudioItem { Id="A", Flow=0, State=1 });
        var duplicate=cache.Read(null);
        Check(AudioDiscovery.IsPartial(duplicate) && ids(duplicate)=="ADE","a duplicate ID cannot invalidate an inventory");
        active.RemoveAt(active.Count-1);
        var complete=cache.Read(null);
        Check(AudioDiscovery.IsPartial(duplicate) && !AudioDiscovery.IsPartial(complete),
            "a new scan cannot overwrite another snapshot's completeness");
        active.RemoveAll(p=>p.Id=="A");
        active.Add(new AudioItem { Id="F", Flow=0, Name="replacement", State=1 });
        Check(ids(cache.Read(new[]{"A"}))=="DEF","an old ID that disappears on an incremental read discovers its replacement");
        int scans=0;
        var lateMetadata=new AudioDiscovery.Cache((flow,warn)=>{
            var live=active.Where(p=>p.Flow==flow && p.State==1).Select(p=>p.Copy()).ToList();
            if (flow==0 && ++scans==1) { live[0].Name=live[0].Id; warn(); }
            return live;
        },(id,warn)=>{ throw new Exception("a partial read must not allow incremental reuse"); },
        p=>new AudioDiscovery.Evidence { Item=p, Form=-1 });
        var cold=lateMetadata.Read(null);
        Check(AudioDiscovery.IsPartial(cold) && ids(cold)=="DEF" &&
            cold.SelectMany(g=>g.Outputs).All(p=>!String.IsNullOrWhiteSpace(p.Name) && p.Name!=p.Id),
            "an active endpoint without a readable friendly name remains visible on cold start");
        var warm=lateMetadata.Read(new[]{"E"});
        Check(!AudioDiscovery.IsPartial(warm) && scans==2 && ids(warm)=="DEF",
            "a later property read restores a complete inventory for policy decisions");
        bool strict=false;
        try { AudioCore.CollectActive(1,n=>{throw new COMException("live guard must reject incomplete evidence");},null); }
        catch(COMException) { strict=true; }
        Check(strict,"the live route guard keeps strict enumeration");
        Check(!AudioDiscovery.IsPartial(new List<SmartGroup>()),"ordinary complete panel snapshots remain compatible");
    }
    public static void Main() {
        Recovery();
        const string model=@"USB\VID_CAFE&PID_0011";
        var a=R("ep1",0,1,model+@"&MI_00\a",model+@"\portA","a",null,"Replacement");
        var b=R("ep2",1,4,model+@"&MI_01\b",model+@"\portA","a",null,"Replacement");
        var grouped=AudioDiscovery.GroupRows(new[]{a,b});
        Check(grouped.Count==1&&grouped[0].Inputs.Count==1&&grouped[0].Outputs.Count==1&&!grouped[0].Infrastructure,"Unseen USB duplex grouped by whole USB parent");
        var clone=R("ep3",0,1,model+@"&MI_00\c",model+@"\portB","b",null,"Replacement");
        Check(AudioDiscovery.GroupRows(new[]{clone})[0].Key==grouped[0].Key,"Single serial-less USB device can move ports");
        var twins=AudioDiscovery.GroupRows(new[]{a,clone});
        Check(twins.Count==2&&twins[0].Key!=twins[1].Key&&twins.All(g=>g.Key!=grouped[0].Key),"Concurrent identical models have distinct keys and do not inherit ambiguous preference");
        Check(twins.Any(g=>g.Key==AudioDiscovery.GroupRows(new[]{clone})[0].Key),"Ambiguity remembered during session");
        a.Serial="SERIAL-R";clone.Serial="SERIAL-R";
        Check(AudioDiscovery.GroupRows(new[]{a,clone}).Select(g=>g.Key).Distinct().Count()==2,"Cloned hardware serials remain separate");
        var stereo=R("s",0,3,@"BTHENUM\a",null,"bt",null,"Headset Stereo");
        var hfp=R("h",0,5,@"BTHHFENUM\b",null,"bt",null,"Headset Hands-Free AG Audio");
        var mic=R("m",1,5,@"BTHHFENUM\b",null,"bt",null,"Headset Hands-Free AG Audio");
        var bt=AudioDiscovery.GroupRows(new[]{stereo,hfp,mic});
        Check(bt.Count==1&&bt[0].Name=="Headset"&&bt[0].Outputs.Count==2&&bt[0].Inputs.Count==1,"Bluetooth stereo/call profiles share one physical group");
        stereo.Container=hfp.Container=mic.Container=null;
        stereo.BluetoothAddress=hfp.BluetoothAddress=mic.BluetoothAddress="001122334455";
        Check(AudioDiscovery.GroupRows(new[]{stereo,hfp,mic}).Count==1,"Bluetooth address from ancestry groups profiles without container");
        stereo.BluetoothAddress=hfp.BluetoothAddress=mic.BluetoothAddress=null;
        var ambiguous=AudioDiscovery.GroupRows(new[]{stereo,hfp,mic});
        Check(ambiguous.Count==2&&ambiguous.Select(g=>g.Name).Distinct().Count()==2,"Matching Bluetooth names alone never merge uncertain devices; duplicate display names distinguished");
        var monitor=R("HDMI1",0,9,@"HDAUDIO\slot",null,null,null,"Monitor");
        var monitor2=R("HDMI2",0,9,@"HDAUDIO\slot",null,null,null,"Second monitor");
        var soft=R("soft",0,1,@"ROOT\MEDIA\0007",null,null,null,"Driver");
        var missing=R("unknown",0,1,null,null,null,null,"Unidentified audio");
        var ports=AudioDiscovery.GroupRows(new[]{monitor,monitor2,soft,missing});
        Check(ports.Count==4&&ports.Count(g=>g.Infrastructure)==3&&ports.Count(g=>g.Virtual)==1,"Two display connectors and software classified separately, unknown physical candidate surfaced");
        var analogOut=R("jack",0,3,@"HDAUDIO\codec",null,null,null,"Codec");
        var analogIn=R("line",1,2,@"HDAUDIO\codec",null,null,null,"Codec");
        analogOut.Sensed=true;analogIn.Sensed=false;
        var analog=AudioDiscovery.GroupRows(new[]{analogOut,analogIn})[0];
        Check(analogIn.Item.JackConnected==false,"explicit unplugged jack survives grouping");
        Check(analog.SensedOutputs.SequenceEqual(new[]{"jack"})&&analog.SensedInputs.Count==0,"Analog jack presence stays scoped to the confirmed direction");
    }
}
