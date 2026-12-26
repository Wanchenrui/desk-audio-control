using System;
using System.Linq;

// All fixtures are generated in memory. The observations mode supports comparison to older releases.
internal static class ScenarioTest
{
    static MicReport Analyze(int sample)
    {
        var analysis=new MicAnalysis();
        var random=new Random(7411+sample);
        var frame=new short[MicAnalysis.Block];
        double hz=171+(sample*43)%3161;
        for (int n=0;n<MicAnalysis.TotalBlocks;n++) {
            double level=.018+.005*Math.Sin(n*.3);
            for (int i=0;i<frame.Length;i++) {
                double t=(n*frame.Length+i)/(double)MicAnalysis.Rate;
                double v=(random.NextDouble()*2-1)*.0001;
                if (sample>=270) v*=340; // Stationary broadband noise.
                else if (n>=30) {
                    if (sample<70) v+=.021*Math.Sin(2*Math.PI*hz*t);
                    else if (sample<150) {
                        double pitch=150+sample%65;
                        v+=level*(Math.Sin(2*Math.PI*pitch*t)+.55*Math.Sin(6*Math.PI*pitch*t)+.35*Math.Sin(14*Math.PI*pitch*t));
                    }
                    else if (sample<220) {
                        double limit=sample<185 ? 1 : .98;
                        v=Math.Max(-limit,Math.Min(limit,1.25*Math.Sin(2*Math.PI*(122+sample%70)*t)));
                    }
                    else v=0;
                }
                frame[i]=(short)(32767*v);
            }
            analysis.Add(frame,-1);
        }
        return analysis.Finish();
    }

    public static void Main()
    {
        int raisedTones=0,low=0,reduced=0,raisedNoise=0;
        for(int i=0;i<300;i++) {
            var r=Analyze(i);
            if (i<70) { if (r.GainDb>0) raisedTones++; }
            else if (i<150) { if (r.Low && r.GainDb>0) low++; }
            else if (i<220) { if (r.Clipping && r.GainDb<0) reduced++; }
            else if (r.GainDb>0) raisedNoise++;
        }
        Console.WriteLine("Synthetic PCM n=300: tones raised={0}/70, weak harmonics recognized={1}/80, clipped reduced={2}/70, silent/noise raised={3}/80",
            raisedTones,low,reduced,raisedNoise);
        int vetoes=0,failed=0;
        foreach(string foreground in new[]{null,"日常","会议","录制","影音","游戏","音乐","专注"})
        for(int bits=0;bits<64;bits++) {
            var s=new SceneSignals { Foreground=foreground, Communicating=(bits&1)!=0, Camera=(bits&2)!=0,
                Capturing=(bits&4)!=0, Unknown=(bits&8)!=0, Away=(bits&16)!=0, SharedBusy=(bits&32)!=0 };
            bool hard=(bits&31)!=0 || foreground=="会议" || foreground=="录制";
            if (hard) vetoes++;
            if (SwitchGuard.Evaluate(s).MaxLevel!=(hard ? -1 : s.SharedBusy ? 1 : 3)) failed++;
        }
        Console.WriteLine("Guard matrix n=512, mandatory blocks={0}, mismatches={1}",vetoes,failed);
        var ps=EqPreset.Load();
        int wrong=0,hit=0,falseHit=0;
        foreach(var preset in ps) {
            var label="Headphones (2- "+preset.Model+" Stereo)";
            var match=EqPreset.Match(ps,label);
            if (match==preset) hit++; else if (match!=null) wrong++;
            if (EqPreset.Match(ps,preset.Model+" MkZZ9")!=null) falseHit++;
        }
        Console.WriteLine("Matching n={0}: driver names correct={1}, wrong={2}, unknown suffix assigned={3}",ps.Length,hit,wrong,falseHit);
#if !BASELINE
        if (raisedTones!=0 || low!=80 || reduced!=70 || raisedNoise!=0 || failed!=0 || hit!=ps.Length || wrong!=0 || falseHit!=0)
            throw new Exception("Review synthetic PCM, guard and label fixtures");
#endif
    }
}
