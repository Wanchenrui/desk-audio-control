using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

internal sealed class EqCandidate
{
    public EqPreset Preset;
    public int Confidence;
    public string Reason;
}
internal static class EqMatcher
{
    static readonly Regex words=new Regex(@"[\p{L}\p{Nd}]+",RegexOptions.Compiled);
    static readonly Regex ordinal=new Regex(@"(^|[\(（])\s*\d{1,2}\s*[-–]\s+(?=[\p{L}\p{Nd}])",RegexOptions.Compiled);
    static readonly string[] decorations=EqPreset.Resource("DeskAudio.EQ.Aliases").Split('\n')
        .Where(s=>s.Length>0 && s[0]!='#').Select(Words).Where(s=>s.Length>0).OrderByDescending(s=>s.Length).ToArray();

    static readonly HashSet<string> generic=new HashSet<string>(new[]{"one","pro","air","plus","max","mini","lite","wireless","edition"});
    static string Words(string name)
    {
        return String.Join(" ",words.Matches((name??"").ToLowerInvariant()).Cast<Match>().Select(m=>m.Value));
    }
    internal sealed class ModelKey
    {
        internal readonly string Full,Compact,Short,ShortCompact;
        internal readonly bool Distinctive;
        internal ModelKey(string name)
        {
            Full=Words(name); Compact=Full.Replace(" ","");
            int space=Full.IndexOf(' ');
            Short=space<0 ? "" : Full.Substring(space+1);
            ShortCompact=Short.Replace(" ","");
            Distinctive=ShortCompact.Length>=3 && ShortCompact.Any(Char.IsLetter) && Short.Split(' ').Any(word=>!generic.Contains(word));
        }
    }

    // Remove only known outer wrappers. Keep "Audio" in a brand and retain unknown model suffixes.
    static void Variants(string name,HashSet<string> variants,int depth)
    {
        if (name.Length==0 || !variants.Add(name) || depth>=6) return;
        foreach (var label in decorations) {
            if (name.StartsWith(label+" ",StringComparison.Ordinal)) Variants(name.Substring(label.Length+1),variants,depth+1);
            if (name.EndsWith(" "+label,StringComparison.Ordinal)) Variants(name.Substring(0,name.Length-label.Length-1),variants,depth+1);
        }
    }
    internal static EqCandidate[] Rank(IEnumerable<EqPreset> catalog,params string[] names)
    {
        var raw=new HashSet<string>(names.Select(Words));
        var variants=new HashSet<string>();
        foreach(string name in names) Variants(Words(ordinal.Replace(name??"","$1")),variants,0);
        var compact=new HashSet<string>(variants.Select(n=>n.Replace(" ","")));
        var padded=raw.Select(n=>" "+n+" ").ToArray();
        var found=new List<EqCandidate>();
        foreach (var p in catalog) {
            var key=p.Index;
            int score=raw.Contains(key.Full) ? 100 : compact.Contains(key.Compact) ? 98 :
                key.Distinctive && compact.Contains(key.ShortCompact) ? 91 :
                padded.Any(n=>n.Contains(" "+key.Full+" ")) ? 78 :
                key.Distinctive && padded.Any(n=>n.Contains(" "+key.Short+" ")) ? 65 : 0;
            if (score>0) found.Add(new EqCandidate { Preset=p,Confidence=score,
                Reason=score>=98 ? "完整厂牌和型号匹配" : score>=90 ? "型号匹配" : "名称包含型号，请确认具体版本" });
        }
        return found.OrderByDescending(c=>c.Confidence).ThenBy(c=>c.Preset.Model,StringComparer.Ordinal).Take(4).ToArray();
    }
    internal static EqPreset Unique(EqCandidate[] ranked)
    {
        return ranked.Length>0 && ranked[0].Confidence>=90 &&
            (ranked.Length==1 || ranked[0].Confidence-ranked[1].Confidence>=6) ? ranked[0].Preset : null;
    }
}
