using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;

internal static class TuningTest
{
    static int count;
    static void Check(bool ok,string title) { if (!ok) throw new Exception(title); count++; }
    static void Throws(Action act,string title)
    {
        try { act(); } catch (InvalidOperationException) { Check(true,title); return; }
        throw new Exception(title);
    }
    public static void Main()
    {
        var blank = new int[0]; int[] source={35,40,45}, target={20,30,40};
        Check(Landing.Plan(50,80,source,target,false)==40,"transfer offset from learned anchors");
        Check(Landing.Plan(95,80,source,target,true)<=40,"headset historical cap");
        Check(Landing.Plan(20,83,blank,blank,true)==35,"cold headset ceiling");
        Check(Landing.Plan(80,0,source,target,true)==0,"zero target stays silent");
        Check(Landing.Plan(40,73,blank,blank,false)==73,"untrained speaker preserves gain");
        Check(Landing.Plan(40,12,blank,blank,true)==12,"cold start never raises level");
        var anchors=new[]{new GainPoint(20,-32),new GainPoint(40,-16),new GainPoint(100,0)};
        Check(Landing.FromDb(-24,anchors)==30,"interpolate native gain between measured endpoint levels");
        Check(Landing.FromDb(-60,anchors)==20 && Landing.FromDb(8,anchors)==100,"clamp gain outside known range");
        Check(LevelPlanner.Curve(new[]{new GainPoint(0,-60),new GainPoint(40,0),new GainPoint(100,-5)})==null,"reversed driver curve");
        var points=new[]{new GainPoint(0,-80),new GainPoint(20,-36),new GainPoint(50,-18),new GainPoint(85,-5),new GainPoint(100,0)};
        Check(LevelPlanner.MeasuredDb(points,85)==-5 && Double.IsNaN(LevelPlanner.MeasuredDb(points,86)),"retain only the observed calibration level");
        Check(Double.IsNaN(LevelPlanner.MeasuredDb(points.Concat(new[]{new GainPoint(85,-9)}).ToArray(),85)),"conflicting readings cannot become anchors");
        var noon=new DateTime(2026,1,5,12,0,0,DateTimeKind.Utc);
        var day=new[]{30,30,32,97}.Select(v=>new ComfortSample { Level=v,Db=v-100,Night=false,Utc=noon }).ToArray();
        var night=Enumerable.Repeat(new ComfortSample { Level=8,Db=-92,Night=true,Utc=noon },5);
        var native=new[]{new GainPoint(0,-100),new GainPoint(50,-50),new GainPoint(100,0)};
        var byDay=LevelPlanner.Plan(30,80,native,native,day,day.Concat(night).ToArray(),true,false,noon);
        Check(byDay.Target==30 && byDay.Ceiling<=32,"reject outlier and separate night history");
        Check(byDay.Steps.Zip(byDay.Steps.Skip(1),(x,y)=>x<=y).All(v=>v),"monotonic dB fade");
        var none=new ComfortSample[0];
        var start=LevelPlanner.Plan(82,18,anchors,anchors,none,none,true,true,DateTime.UtcNow);
        Check(start.Target<=18 && start.Steps.Last()==start.Target,"cold-start ramp is bounded");
        var folder=Path.Combine(Path.GetTempPath(),"DeskAudio.Tune."+Guid.NewGuid().ToString("N"));
        try {
            var settings=new SettingsFile(folder,()=>new Dictionary<string,string>());
            var levels=new Dictionary<string,int> { {"port",80} };
            var tuning=new VolumeTuning(settings,id=>levels[id],(id,v)=>levels[id]=v);
            tuning.Learn("group",30); tuning.Learn("group",35);
            Check(tuning.History("group").SequenceEqual(new[]{30,35}),"stable per-device comfort");
            tuning.Learn("db",40,-18); Check(tuning.Anchors("db")[0].Db==-18,"device-native gain persists with comfort level");
            Check(tuning.History("other").Length==0,"independent histories");
            var tx=tuning.Begin("port","route",10);
            Check(levels["port"]==10,"attenuate before route");
            tuning.Step(tx,23);
            Check(levels["port"]==23,"ramp checkpoint");
            var restarted=new VolumeTuning(new SettingsFile(folder,null),id=>levels[id],(id,v)=>levels[id]=v);
            Check(restarted.Restore("port","route") && levels["port"]==80,"restart restores original level");
            tx=tuning.Begin("port","next",12);
            levels["port"]=44;
            Throws(()=>tuning.Step(tx,20),"manual adjustment stops ramp");
            Throws(()=>tuning.Restore("port","next"),"undo respects user edit");
            Check(levels["port"]==44,"external level preserved");
            tx=tuning.Begin("port","one",15); restarted.Begin("port","two",15);
            Throws(()=>tuning.Step(tx,16),"other desktop owns an identical current level");
            Check(!tuning.Restore("port","one") && levels["port"]==15,"stale desktop cannot undo newer ramp");
            tuning.Forget("group"); Check(tuning.History("group").Length==0,"forget calibration");
        } finally { Directory.Delete(folder,true); }

        var silent=Analyze(0,0,0,false);
        Check(silent.Silent && silent.GainChange==0,"silence never increases gain");
        Check(Analyze(.002,.015,0,false).SteadyToneHz!=0,"constant 400 Hz is a tone");
        Check(Analyze(.002,1.6,0,false).Clipping,"clipped voice");
        Check(Analyze(.09,.22,0,false).Noisy,"noisy quiet phase");
        Check(Analyze(.06,.18,50,false).HumHz==50,"50 Hz hum");
        Check(Analyze(.06,.18,60,false).HumHz==60,"60 Hz hum");
        Check(Analyze(.06,.18,0,false).HumHz==0,"other tones not hum");
        Check(Analyze(.03,.3,0,true).EchoRisk,"correlated render envelope");
        Check(!silent.EchoAssessed,"no output activity is inconclusive");

        Check(Analyze(.002,0,0,false).NoSpeech,"missing voice prompts a retry");
        Check(MicAdvisor.Adjustment(silent)==0,"never amplify a silent input");
        Check(MicAdvisor.Target(Analyze(.002,1.6,0,false),60,new GainPoint[0])<60,"clipping without a driver curve reduces gain");

        var middle=AnalyzeFrames((n,t)=>n==53 ? 1.4*Math.Sin(2*Math.PI*400*t) : 0);
        Check(middle.Clipping && middle.GainDb<0,"isolated mid-speech clipping survives VAD");
        var dirty=AnalyzeFrames((n,t)=>(n>=10 && n<22 || n>=30 ? .2 : .001)*Math.Sin(2*Math.PI*400*t));
        Check(dirty.QuietContaminated && !dirty.Noisy && dirty.GainDb==0,"quiet speech prompts retry");
        var harmonic=AnalyzeFrames((n,t)=>n<30 ? .03*Math.Sin(2*Math.PI*60*t)+.05*Math.Sin(2*Math.PI*120*t) :
            .2*Math.Sin(2*Math.PI*400*t));
        Check(harmonic.HumHz==60,"identify harmonic-rich mains hum");
        var tone=AnalyzeFrames((n,t)=>.04*Math.Sin(2*Math.PI*950*t));
        Check(Math.Abs(tone.ToneHz-950)<20 && tone.GainDb==0,"stable midrange tone");
        Check(AnalyzeFrames((n,t)=>.04*Math.Sin(2*Math.PI*(n%2==0 ? 800 : 1250)*t)).ToneHz==0,"alternating tones are not stationary");
        var noise=new Random(42);
        Check(AnalyzeFrames((n,t)=>.08*(noise.NextDouble()*2-1)).HumHz==0,"broadband noise without mains energy");
        var mixed=AnalyzeFrames((n,t)=>.03*Math.Sin(2*Math.PI*50*t)+.08*(noise.NextDouble()*2-1));
        Check(mixed.HumHz==50,"mains line retained with broadband noise");
        Check(AnalyzeFrames((n,t)=>n<10 ? .08*Math.Sin(2*Math.PI*50*t) : 0).HumHz==0,"one brief hum window");
        var envelope=Enumerable.Range(0,MicAnalysis.TotalBlocks).Select(n=>(float)(.05+.4*noise.NextDouble())).ToArray();
        var echo=AnalyzeFrames((n,t)=>n<10 ? 0 : envelope[n-10]*Math.Sin(2*Math.PI*750*t),n=>envelope[n]);
        Check(echo.EchoRisk && echo.EchoDelayMs==500,"delayed render correlation at the edge of the search");
        Check(AnalyzeFrames((n,t)=>.08*Math.Sin(2*Math.PI*35*t)).Rumble,"low-frequency rumble");
        Check(AnalyzeFrames((n,t)=>.08*Math.Sin(2*Math.PI*9000*t)).Hiss,"high-frequency noise");
        Check(AnalyzeFrames((n,t)=>n<30 ? 0 : .08*Math.Sin(2*Math.PI*400*t)+.05*Math.Sin(2*Math.PI*2200*t)).NarrowBand,
            "voice band with absent upper frequencies");
        foreach(int hz in new[]{250,440,1000,2000,3000}) {
            var whistle=AnalyzeFrames((n,t)=>n<30 ? 0 : .02*Math.Sin(2*Math.PI*hz*t));
            Check(whistle.NoSpeech && whistle.GainDb==0 && whistle.VoiceBlocks==0,"stationary whistle in speech period "+hz);
        }
        var plateau=AnalyzeFrames((n,t)=>n<30 ? 0 : Math.Min(.98,1.25*Math.Abs(Math.Sin(2*Math.PI*200*t))));
        Check(plateau.Clipping && plateau.GainDb<0,"near-rail flat top");
        var modulated=AnalyzeFrames((n,t)=>n<30 ? 0 : .02*(.7+.25*Math.Sin(n*.3))*
            (Math.Sin(2*Math.PI*220*t)+.6*Math.Sin(2*Math.PI*660*t)+.45*Math.Sin(2*Math.PI*1700*t)));
        Check(modulated.Low && modulated.GainDb>0 && modulated.VoiceBlocks>=15,"low, varying harmonic input remains diagnosable");
        var catalog=EqPreset.Load();
        var hd=EqPreset.Match(catalog,"耳机 (Sennheiser HD 600 Stereo)");
        Check(hd!=null && hd.Model=="Sennheiser HD 600","measured model match");
        Check(EqPreset.Match(catalog,"Headphones (2- Sennheiser HD 600 Stereo)")==hd,"driver ordinal inside wrapper");
        Check(EqPreset.Match(catalog,"Headphones (2- Sennheiser HD 600 MkZZ9 Stereo)")==null,"keep unknown suffix");
        Check(EqPreset.Match(catalog,"Headphones (Sennheiser HD 600 Stereo)","Sony WH-1000XM4")==null,"abstain on conflicting exact labels");
        Check(EqPreset.Match(catalog,"HD 6000 USB")==null,"model number boundary");
        Check(EqMatcher.Rank(catalog,"USB One","Pro").All(c=>c.Preset.Model!="Beats Pro" && c.Preset.Model!="Verum One"),
            "generic short names cannot identify these headphones");
        Check(EqPreset.Match(catalog,"Verum One")!=null && EqPreset.Match(catalog,"Beats Pro")!=null,"full branded generic models still match");
        Check(EqPreset.Match(catalog,"USB DAC")==null,"unknown stays unmatched");
        Check(hd.Export().Contains("Preamp:") && hd.Export().Contains("Filter 1:"),"Equalizer APO export");
        Check(EqPreset.Match(catalog,"LE_Sennheiser HD 600 Stereo")==hd,"transport prefix");
        Check(EqMatcher.Unique(EqMatcher.Rank(catalog,"Sennheiser HD 600 special edition"))==null,"unlisted variant requires confirmation");
        Check(EqPlanner.Supported(hd,48000) && !EqPlanner.Supported(hd,8000),"endpoint Nyquist limit");
        var flat=EqPlanner.Plan(hd,0,48000);
        Check(flat.Filter.Preamp==0 && flat.Filter.Rows.All(r=>r.Gain==0),"zero strength is flat");
        var positive=hd.WithParameters(flat.Filter.Rows,4);
        Check(EqPlanner.Plan(positive,100,48000).Filter.Preamp==0,"positive source preamp cannot boost a flat response");
        var silentBands=new TuningStream.BandReading { Hz=Enumerable.Repeat(500.0,24).ToArray(),Power=new double[24] };
        Check(silentBands.Compare(silentBands,flat).Contains("有效频带不足"),"zero baseline cannot produce a dB reading");
        var measured=new TuningStream.BandReading { Hz=silentBands.Hz,Power=Enumerable.Repeat(1.0,24).ToArray() };
        measured.Power[0]=Double.PositiveInfinity; measured.Power[1]=0; measured.Power[2]=Double.NaN;
        Check(measured.Compare(measured,flat).StartsWith("21 个频带"),"discard invalid or silent bins without losing valid bands");
        var half=EqPlanner.Plan(hd,50,48000);
        Check(half.HeadroomDb>=0 && Math.Abs(half.Filter.Rows[0].Gain-hd.Rows[0].Gain/2)<.001,"scaled filters retain headroom");
        string apoDir=Path.Combine(Path.GetTempPath(),"DeskAudio.Apo."+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(apoDir);
        try {
            string main=Path.Combine(apoDir,"config.txt"), endpoint="{0.0.0.00000000}.{00000000-0000-4000-a000-000000000123}";
            byte[] original={35,32,65,10};
            File.WriteAllBytes(main,original);
            var bridge=new ApoBridge(apoDir);
            bridge.Change(endpoint,half,delegate {});
            Check(File.ReadAllText(main).Contains("Device: 00000000-0000-4000-a000-000000000123"),"scope APO to endpoint");
            bridge.Change(endpoint,null,delegate {});
            Check(File.ReadAllBytes(main).SequenceEqual(original),"byte-identical APO restore");
            bridge.Change(endpoint,half,delegate {});
            string ledger=Path.Combine(apoDir,"DeskAudio-state.json");
            string second="{0.0.0.00000000}.{00000000-0000-4000-a000-000000000124}";
            var prior=File.ReadAllBytes(main);
            int guards=0;
            Throws(()=>bridge.Change(second,flat,delegate { if (++guards==2) throw new InvalidOperationException("interrupted"); }),
                "stop after prepared state and immutable fragment");
            var pending=File.ReadAllBytes(ledger);
            bool managed;
            var reopened=new ApoBridge(apoDir);
            Check(File.ReadAllBytes(main).SequenceEqual(prior) && reopened.Applied(second,out managed)==null && !managed,
                "pre-commit interruption preserves old active entries");
            reopened.Change(second,flat,delegate {});
            File.WriteAllBytes(ledger,pending); // Process exited after replacing the main file, before promotion.
            reopened=new ApoBridge(apoDir);
            Check(reopened.Applied(second,out managed)!=null && managed && reopened.Applied(endpoint,out managed)!=null,
                "post-commit interruption recovers both endpoints");
            reopened.Change(second,null,delegate {});
            Check(File.ReadAllBytes(main).SequenceEqual(prior) && Directory.GetFiles(apoDir,"DeskAudio-*.txt").Length==1,
                "restore only the interrupted endpoint and release its fragment");
            File.AppendAllText(main,"# external");
            bool refused=false;
            try { bridge.Change(endpoint,null,delegate {}); } catch (IOException) { refused=true; }
            Check(refused && File.ReadAllText(main).EndsWith("# external"),"preserve newer user edits");
        } finally { Directory.Delete(apoDir,true); }
        var a=hd.Preview(false); var b=hd.Preview(true);
        Check(a.Length==b.Length && !a.SequenceEqual(b),"A/B uses actual filter");
        Check(a.SequenceEqual(EqPreset.Reference()),"comfort reference is the flat A sample");
        Check(catalog.Length==734 && catalog.Count(p=>p.Category=="in-ear")==212 && catalog.All(p=>p.Export().Contains("Filter 10:") && p.Export().Contains("oratory1990") && !p.Parameters.Contains("Category")),"complete measured catalog with attribution");
        Check(hd.Category=="over-ear" && hd.Source.EndsWith("/over-ear/Sennheiser%20HD%20600"),"over-ear source link");
        var inEar=catalog.First(p=>p.Category=="in-ear");
        Check(inEar.Source.Contains("/in-ear/") && inEar.Export().Contains("/in-ear/"),"in-ear source link follows its category");
        Check(catalog.Select(p=>p.Model).Distinct(StringComparer.OrdinalIgnoreCase).Count()==catalog.Length,"model names are unique");
        Check(a.Max(v=>Math.Abs((int)v))<4000 && b.Max(v=>Math.Abs((int)v))<4000,"bounded audition");
        Check(catalog.All(p=>p.Rows.Count>=10 && p.Rows.All(r=>r.Hz>0 && r.Q>0 && (r.Type=="PK" || r.Type=="LSC" || r.Type=="HSC"))),"filter rows are exposed for display");
        Console.WriteLine(count+" P3 tuning checks passed.");
    }

    static MicReport AnalyzeFrames(Func<int,double,double> signal,Func<int,float> playback=null)
    {
        var analysis=new MicAnalysis();
        for (int n=0;n<MicAnalysis.TotalBlocks;n++) {
            var frame=new short[MicAnalysis.Block];
            for (int i=0;i<frame.Length;i++) {
                double x=signal(n,(n*frame.Length+i)/(double)MicAnalysis.Rate);
                frame[i]=(short)(Math.Max(-1,Math.Min(1,x))*32767);
            }
            analysis.Add(frame,playback==null ? 0 : playback(n));
        }
        return analysis.Finish();
    }

    static MicReport Analyze(double quiet,double voice,int hum,bool echo)
    {
        var analysis=new MicAnalysis();
        for(int block=0;block<100;block++)
        {
            var samples=new short[MicAnalysis.Block];
            double render=.05+.65*(.5+.5*Math.Sin(block*.67))*(.65+.35*Math.Cos(block*.33));
            double amplitude=echo ? render*.3 : block<30 ? quiet : voice;
            double hz=block<30 && hum!=0 ? hum : 400;
            for(int i=0;i<samples.Length;i++) {
                double x=amplitude*Math.Sin((block*samples.Length+i)*2*Math.PI*hz/MicAnalysis.Rate);
                samples[i]=(short)(Math.Max(-1,Math.Min(1,x))*32767);
            }
            analysis.Add(samples, echo ? (float)render : 0);
        }
        return analysis.Finish();
    }
}
