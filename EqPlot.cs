using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

// Shape of the filter bank at its actual playback rate. Preamp attenuation
// is listed separately, just as it is in the exported filter file.
internal sealed class EqPlot : UiControl
{
    EqPlan plan;
    const int Steps=384;
    readonly double[] values=new double[Steps+1];
    double upper=20000,limit;
    int probe=-1;
    int P(float value) { return Theme.Px(this,value); }

    public EqPlot()
    {
        TabStop=false; SetStyle(ControlStyles.Selectable,false);
        AccessibleName="均衡曲线，不含前置增益";
        AccessibleRole=AccessibleRole.Chart;
    }
    double Hz(double index) { return 20*Math.Pow(upper/20,index/Steps); }
    public void Bind(EqPlan next)
    {
        if (next==plan) return;
        plan=next;
        if(plan!=null) {
            upper=Math.Min(20000,plan.Rate*.5);
            var bands=plan.Filter.Rows.Select(r=>new EqPreset.Band(r.Type,r.Hz,r.Gain,r.Q,plan.Rate)).ToArray();
            double max=0;
            for(int i=0;i<=Steps;i++) {
                double c=Math.Cos(2*Math.PI*Hz(i)/plan.Rate);
                double gain=0;
                foreach(var band in bands) gain+=band.ResponseDb(c,2*c*c-1);
                values[i]=gain;
                max=Math.Max(max,Math.Abs(gain));
            }
            limit=Math.Max(6,3*Math.Ceiling(max/3.0));
            AccessibleDescription=plan.Filter.Model+"，"+plan.Strength+"%，"+plan.Rate+" Hz";
        } else { probe=-1; AccessibleDescription="尚未选择型号"; }
        Invalidate();
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (plan==null) return;
        int next=(int)Math.Round((e.X-P(38))*Steps/(double)Math.Max(1,Width-P(56)));
        if(next!=probe) { probe=next; Invalidate(); }
    }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); probe=-1; Invalidate(); }
    protected override void OnPaint(PaintEventArgs e)
    {
        if (ClientSize.Width<P(130) || Height<P(58)) return;
        var g=e.Graphics; float k=Theme.K(this); Theme.Quality(g);
        var label=Theme.Face(this,8.5f);
        if (plan==null) {
            Theme.Draw(g,"请先选择耳机型号",Theme.Face(this,10f),ClientRectangle,Theme.Muted,TextFormatFlags.HorizontalCenter);
            return;
        }
        bool small=Height<P(110);
        int left=P(38),right=Width-P(18),w=right-left,top=P(small?7:30),bottom=Height-P(small?19:25);
        int mid=(top+bottom)/2;
        if (bottom<=top || w<1) return;
        bool probing=probe>=0 && probe<=Steps;
        if(!small) {
            string readout=probing ? Hz(probe).ToString("0")+" Hz    "+values[probe].ToString("+0.0;-0.0;0.0")+" dB" : "滤波器增益   dB   （不含前置增益）";
            Theme.Draw(g,readout,label,new Rectangle(0,0,Width,P(23)),probing ? Theme.Accent : Theme.Muted,TextFormatFlags.Left);
        }
        using(var rule=new Pen(Theme.Border))
        using(var axis=new Pen(Theme.Track)) {
            for(int n=-1;n<=1;n++) {
                int y=n==1 ? top : n==0 ? mid : bottom;
                g.DrawLine(n==0 ? axis : rule,left,y,right,y);
                Theme.Draw(g,(n*limit).ToString("+0;-0;0"),label,new Rectangle(0,y-P(9),left-P(6),P(18)),Theme.Muted,TextFormatFlags.Right);
            }
            foreach(int hz in new[]{20,100,1000,10000}) {
                if (hz>=upper) continue;
                int x=left+(int)Math.Round(w*Math.Log(hz/20.0)/Math.Log(upper/20.0));
                g.DrawLine(rule,x,top,x,bottom);
                string name=hz>=1000 ? hz/1000+"k" : hz==20 ? "20 Hz" : hz.ToString();
                Theme.Draw(g,name,label,new Rectangle(x-P(23),bottom,P(46),Height-bottom),Theme.Muted,TextFormatFlags.HorizontalCenter);
            }
            var curve=new PointF[Steps+1];
            for(int i=0;i<=Steps;i++) curve[i]=new PointF(left+i*w/(float)Steps,mid-(float)(values[i]/limit*(bottom-top)*.5));
            using(var stroke=new Pen(Theme.Accent,Math.Max(1.5f,1.8f*k))) g.DrawLines(stroke,curve);
            if(probing) {
                var point=curve[probe];
                using(var pen=new Pen(Theme.Muted)) g.DrawLine(pen,point.X,top,point.X,bottom);
                using(var a=new SolidBrush(Theme.Accent)) g.FillEllipse(a,point.X-3*k,point.Y-3*k,6*k,6*k);
            }
        }
    }
}
