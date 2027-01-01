using System;
using System.Linq;
using System.Collections.Generic;

// Manual switching is intentionally independent of automatic eligibility.
internal static class EndpointViewTest
{
    static int count;
    static void Check(bool ok,string test) { if (!ok) throw new Exception(test); count++; }
    static AudioItem Port(string id,string name,int flow)
    {
        return new AudioItem { Id=id,Name=name,Flow=flow,State=1 };
    }
    public static void Main()
    {
        var sonar=new SmartGroup { Name="Sonar Virtual Audio Device",Virtual=true,Key="v",Kind="虚拟音频" };
        sonar.Outputs.Add(Port("chat","Sonar - Chat (Sonar Virtual Audio Device)",0));
        sonar.Outputs.Add(Port("game","Sonar - Gaming (Sonar Virtual Audio Device)",0));
        sonar.Inputs.Add(Port("mic","Sonar - Microphone (Sonar Virtual Audio Device)",1));
        var usb=new SmartGroup { Name="USB Speaker",Key="u",Kind="USB" };
        usb.Outputs.Add(Port("speaker","扬声器 (USB Speaker)",0));
        usb.Inputs.Add(Port("line","麦克风 (USB Speaker)",1));
        var screen=new SmartGroup { Name="Monitor",Key="d",Kind="显示器音频",Infrastructure=true };
        screen.Outputs.Add(Port("display","U27 (Digital Display Audio)",0));
        var devices=new List<SmartGroup>{sonar,usb,screen};
        var choices=EndpointView.Rows(devices,0);
        Check(choices.Count==4 && choices.Select(r=>r.Port.Id).Distinct().Count()==4,"all four outputs");
        Check(choices[0].Title=="USB Speaker" && choices[1].Title=="U27","primary physical and display names");
        Check(choices[2].Title=="Sonar - Chat" && choices[3].Title=="Sonar - Gaming","same adapter exposes individual profiles");
        Check(!choices[0].Headset && EndpointView.Rows(devices,0,g=>"headphones")[0].Headset,
            "a manual usage hint changes the symbol but never suppresses an endpoint");
        var mics=EndpointView.Rows(devices,1);
        Check(mics.Count==2 && mics.Any(p=>p.Port.Id=="mic"),"virtual input visible by default");
        var names=choices.Select(c=>c.Port.Id).ToArray();
        devices.Reverse(); sonar.Outputs.Reverse();
        Check(names.SequenceEqual(EndpointView.Rows(devices,0).Select(c=>c.Port.Id)),"stable order ignores enumeration order");
        Check(EndpointView.Find(devices,1,"GAME")==null && EndpointView.Find(devices,0,"GAME").Id=="game","exact flow and case-insensitive key");
        usb.Outputs.Add(Port("twin","扬声器 (USB Speaker)",0));
        usb.Outputs.Last().Presence=new PresenceResult("已离线","插头已拔出",-1);
        var twins=EndpointView.Rows(devices,0).Where(d=>d.Group==usb).ToArray();
        Check(twins.Length==2 && twins[0].Title!=twins[1].Title && twins.Count(t=>t.Available)==1,"distinct duplicate labels and offline status");
        Check(EndpointView.Rows(new SmartGroup[0],1).Count==0,"empty input list");
        Check(EndpointView.Name(Port("b","Headphones (DAC (USB))",0))=="DAC (USB)","nested parentheses");
        Check(EndpointView.Name(Port("b","Music (Front) connector",0))=="Music (Front) connector","do not truncate identity");
        var split=new[]{"a","a","chat"};
        Check(EndpointView.Targets(split,"b",RouteScope.Default).SequenceEqual(new[]{"b","b","chat"}),"leave dedicated communications alone");
        Check(EndpointView.Targets(split,"b",RouteScope.Calls).SequenceEqual(new[]{"a","a","b"}),"call only");
        Check(EndpointView.Targets(split,"b",RouteScope.All).SequenceEqual(new[]{"b","b","b"}),"explicitly unify");
        Check(EndpointView.Targets(new[]{"a","a","A"},"b",RouteScope.Default).All(i=>i=="b"),"communications follow unified default");
        Check(EndpointView.Targets(new string[3],"b",RouteScope.Default).All(i=>i=="b"),"initial default on empty roles");
        Check(split.SequenceEqual(new[]{"a","a","chat"}),"preserve before-image");
        var visit=EndpointView.Targets(split,"chat",RouteScope.Default);
        Check(EndpointView.Targets(visit,"b",RouteScope.Default,"chat").SequenceEqual(new[]{"b","b","chat"}),"visiting a fixed call endpoint does not clear its pin");
        Check(EndpointView.Targets(visit,"b",RouteScope.Default,"retired").All(s=>s=="b"),"a stale pin cannot steal calls");
        Check(EndpointView.Targets(split,"a",RouteScope.Follow).SequenceEqual(new[]{"a","a","a"}),"explicit follow");
        bool refused=false;
        try { EndpointView.Targets(new string[3],"b",RouteScope.Calls); } catch (InvalidOperationException) { refused=true; }
        Check(refused,"incomplete default cannot silently take over media");
        Console.WriteLine(count+" endpoint view and role policy checks passed.");
    }
}
