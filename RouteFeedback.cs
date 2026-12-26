using System;
using System.Collections.Generic;
using System.Linq;

// Judge retention against the whole timeline before filtering by device or scene.
internal sealed class ChoiceHistory
{
    public readonly DateTime Now;
    public readonly List<DecisionRecord> Rows;
    readonly HashSet<string> shortLived=new HashSet<string>();
    readonly HashSet<string> corrected=new HashSet<string>();
    public ChoiceHistory(IEnumerable<DecisionRecord> rows,DateTime now)
    {
        Now=now.ToUniversalTime();
        Rows=rows.Where(r=>!r.Imported && r.Utc.ToUniversalTime()<=Now).OrderBy(r=>r.Utc.ToUniversalTime()).ToList();
        DecisionRecord last=null;
        foreach(var r in Rows) {
            bool correction=r.Result=="undone" || r.Result=="corrected";
            if (correction && r.Related!=null) corrected.Add(r.Related);
            if (!correction && r.Result!="manual" && r.Result!="applied") continue;
            if (last!=null && last.Id!=r.Id && (r.Utc.ToUniversalTime()-last.Utc.ToUniversalTime()).TotalSeconds<30)
                shortLived.Add(last.Id);
            last=correction ? null : r;
        }
    }
    public static bool Automatic(DecisionRecord r) { return r.Result=="applied" && r.Source!="执行建议"; }
    public bool Corrected(DecisionRecord r) { return corrected.Contains(r.Id); }
    public bool Settled(DecisionRecord r)
    {
        return (r.Result=="manual" || r.Result=="applied") && !shortLived.Contains(r.Id)
            && (!r.ObservedSeconds.HasValue || r.ObservedSeconds.Value>=30)
            && (Now-r.Utc.ToUniversalTime()).TotalSeconds>=30;
    }
}

// Posterior acceptance odds within one device/scene. No exploration on live routes.
internal sealed class RouteFeedback
{
    const int Prior=4, MinimumOutcomes=8;
    public int Kept, Corrected;
    public int Offset
    {
        get {
            if (Kept+Corrected<MinimumOutcomes) return 0;
            double odds=(Prior+Kept)/(double)(Prior+Corrected);
            return (int)Math.Round(Math.Max(-18,Math.Min(18,10*Math.Log(odds))));
        }
    }
    public static RouteFeedback From(IEnumerable<DecisionRecord> rows,string key,string scene,DateTime now)
    {
        return From(new ChoiceHistory(rows,now),key,scene);
    }
    public static RouteFeedback From(ChoiceHistory history,string key,string scene)
    {
        var feedback=new RouteFeedback();
        foreach(var r in history.Rows) {
            if (!ChoiceHistory.Automatic(r) || r.DeviceKey!=key || r.Scene!=scene) continue;
            if (history.Corrected(r)) feedback.Corrected++;
            else if (history.Settled(r)) feedback.Kept++;
        }
        return feedback;
    }
    public static double Probability(double lead) { return 1/(1+Math.Exp(-lead/20.0)); }
}
