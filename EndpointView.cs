using System;
using System.Collections.Generic;
using System.Linq;

// The addressable unit on the panel is a Windows endpoint, not a physical
// group. The latter still owns usage preferences and automatic routing.
internal enum RouteScope { Default, Calls, Follow, All }

internal sealed class EndpointView
{
    public readonly SmartGroup Group;
    public readonly AudioItem Port;
    public readonly string Kind;
    public readonly bool Headset;
    public string Title;
    public bool Available { get { return DevicePresence.Available(Port); } }
    public int Form { get { int form; return Group.Forms.TryGetValue(Port.Id,out form) ? form : -1; } }

    EndpointView(SmartGroup group,AudioItem port,Func<SmartGroup,string> usage)
    {
        Group=group; Port=port; Title=Name(port);
        if (!group.Virtual && port.Flow==0 && Form!=7 && Form!=8 && group.Kind!="显示器音频") {
            string mode=usage==null || String.IsNullOrEmpty(group.Key) ? null : usage(group);
            Headset=mode=="headphones" || mode=="duplex" || Form==3 || Form==5;
        }
        if (group.Virtual) Kind="虚拟";
        else if (group.Kind=="显示器音频") Kind="显示器";
        else if (Form==7 || Form==8) Kind="数字";
        else if (group.Kind=="Bluetooth") Kind=SmartPolicy.HandsFree(port) ? "蓝牙免提" : "蓝牙";
        else if (group.Kind=="板载音频") Kind=port.Flow==1 ? Form==4 ? "麦克风" : "板载" : Headset ? "耳机" : Form==1 ? "扬声器" : "板载";
        else Kind=group.Kind=="其他音频" ? "" : group.Kind;
    }

    static readonly StringComparer Ids=StringComparer.OrdinalIgnoreCase;
    static IEnumerable<AudioItem> Ports(SmartGroup group,int flow)
    {
        return flow==0 ? group.Outputs : group.Inputs;
    }
    public static AudioItem Find(IEnumerable<SmartGroup> groups,int flow,string id)
    {
        if (String.IsNullOrEmpty(id)) return null;
        return groups.SelectMany(g=>Ports(g,flow)).FirstOrDefault(p=>Ids.Equals(p.Id,id));
    }
    public static string Name(AudioItem item)
    {
        if (item==null) return "未指定";
        string raw=(item.Name??"").Trim();
        if (raw.Length==0 || raw==item.Id) return String.IsNullOrWhiteSpace(item.Bus) ?
            (item.Flow==0 ? "未命名输出" : "未命名输入") : item.Bus;
        int split=raw.IndexOf(" (",StringComparison.Ordinal);
        if (split<=0 || !raw.EndsWith(")",StringComparison.Ordinal)) return raw;
        string name=raw.Substring(0,split).Trim(), adapter=raw.Substring(split+2,raw.Length-split-3).Trim();
        if (adapter.Length==0) return raw;
        // Keep the model on generic devices. Keep the endpoint on adapters
        // whose Windows interface name is shared by several routes.
        switch (name.ToLowerInvariant()) {
            case "扬声器": case "麦克风": case "话筒": case "耳机": case "耳麦":
            case "speakers": case "speaker": case "headphones": case "microphone": case "headset":
                return adapter;
        }
        if (Ids.Equals(adapter,item.Bus) || adapter.EndsWith(" Audio",StringComparison.OrdinalIgnoreCase) ||
            adapter.EndsWith(" Audio Device",StringComparison.OrdinalIgnoreCase) || adapter.IndexOf("Virtual",StringComparison.OrdinalIgnoreCase)>=0)
            return name;
        return raw;
    }
    static int Rank(EndpointView view)
    {
        if (view.Group.Virtual) return 3;
        if (view.Group.Kind=="显示器音频") return 2;
        return view.Group.Infrastructure ? 1 : 0;
    }
    public static List<EndpointView> Rows(IEnumerable<SmartGroup> groups,int flow,Func<SmartGroup,string> usage=null)
    {
        var rows=groups.SelectMany(g=>Ports(g,flow).Select(p=>new EndpointView(g,p,usage)))
            .OrderBy(Rank).ThenBy(x=>x.Title,StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(x=>x.Port.Id,Ids).ToList();
        foreach (var same in rows.GroupBy(x=>x.Title,Ids).Where(t=>t.Count()>1)) {
            bool unique=same.Select(x=>x.Port.Name).Distinct(Ids).Count()==same.Count();
            int n=1;
            foreach (var row in same) row.Title=unique ? row.Port.Name : row.Title+"  ("+(n++)+")";
        }
        return rows;
    }

    public static string[] Targets(string[] before,string id,RouteScope scope,string dedicated=null)
    {
        if (before==null || before.Length!=3 || String.IsNullOrEmpty(id))
            throw new InvalidOperationException("没有读到默认设备，请刷新后重试。");
        if (scope==RouteScope.Calls || scope==RouteScope.Follow) {
            if (String.IsNullOrEmpty(before[0]) || String.IsNullOrEmpty(before[1]))
                throw new InvalidOperationException("请先选好默认设备，再单独设置通话。");
            return new[] {before[0],before[1],scope==RouteScope.Follow ? before[1] : id};
        }
        bool split=scope==RouteScope.Default && !String.IsNullOrEmpty(before[2]) &&
            (!Ids.Equals(before[1],before[2]) || Ids.Equals(dedicated,before[2]));
        return new[] {id,id,split ? before[2] : id};
    }
}
