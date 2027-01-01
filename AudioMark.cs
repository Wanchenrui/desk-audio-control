using System;
using System.Drawing;
using System.Drawing.Drawing2D;

internal enum Mark { None, Speaker, Mic, Headphones, Screen, Cable, Digital, Jack, Bluetooth, Check, More,
    Search, Refresh, Mixer, Down, History, Right, Info, MuteSpeaker, MuteMic, Phone, Settings, Power }

// All panel symbols share a 24 unit grid. A small number of straight
// segments in the ports and cables are preferable to font substitutions.
internal static class AudioMark
{
    public static Mark Device(EndpointView row)
    {
        if (row.Group.Virtual) return Mark.Cable;
        if (row.Group.Kind=="显示器音频") return Mark.Screen;
        if (row.Group.Kind=="Bluetooth") return Mark.Bluetooth;
        if (row.Form==7 || row.Form==8) return Mark.Digital;
        if (row.Form==2 || row.Form==6) return Mark.Jack;
        if (row.Port.Flow==1) return Mark.Mic;
        if (row.Headset) return Mark.Headphones;
        return Mark.Speaker;
    }
    static void Line(Graphics g,Pen p,params float[] points)
    {
        var pair=new PointF[points.Length/2];
        for(int i=0;i<pair.Length;i++) pair[i]=new PointF(points[2*i],points[2*i+1]);
        g.DrawLines(p,pair);
    }
    public static void Draw(Graphics g,Mark icon,Rectangle rect,Color color)
    {
        if (icon==Mark.None || rect.Width<1 || rect.Height<1) return;
        var saved=g.Save();
        try {
            Theme.Quality(g);
            g.TranslateTransform(rect.X,rect.Y);
            g.ScaleTransform(rect.Width/24f,rect.Height/24f);
            using(var pen=new Pen(color,1.65f) { StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round })
            using(var brush=new SolidBrush(color)) {
                switch(icon) {
                    case Mark.Search:
                        g.DrawEllipse(pen,3,3,13,13);
                        g.DrawLine(pen,14.5f,14.5f,21,21);
                        break;
                    case Mark.Speaker: case Mark.MuteSpeaker:
                        Line(g,pen,2,9,6.5f,9,12,4,12,20,6.5f,15,2,15,2,9);
                        if (icon==Mark.MuteSpeaker) {
                            g.DrawLine(pen,16,10,21,15); g.DrawLine(pen,16,15,21,10);
                        } else {
                            g.DrawArc(pen,8,6.6f,10,10.8f,-50,100);
                            g.DrawArc(pen,4,2,18,20,-47,94);
                        }
                        break;
                    case Mark.Mic: case Mark.MuteMic:
                        Theme.Outline(g,new RectangleF(8.4f,2,7.2f,12.5f),3.6f,color,1.75f);
                        g.DrawArc(pen,5,4.5f,14,13.4f,0,180); g.DrawLine(pen,12,18,12,22);
                        g.DrawLine(pen,9,22,15,22);
                        if (icon==Mark.MuteMic) g.DrawLine(pen,3,3,21,21);
                        break;
                    case Mark.Headphones:
                        g.DrawArc(pen,3,3,18,19,180,180);
                        Theme.Outline(g,new RectangleF(3,12,5,8),1.8f,color,1.65f);
                        Theme.Outline(g,new RectangleF(16,12,5,8),1.8f,color,1.65f);
                        break;
                    case Mark.Screen:
                        Theme.Outline(g,new RectangleF(2,4,20,13),1.6f,color,1.65f);
                        g.DrawLine(pen,12,17,12,20.5f); g.DrawLine(pen,8,20.5f,16,20.5f); break;
                    case Mark.Cable:
                        Line(g,pen,3,8,3,5,7,5,7,9,3,9,3,8);
                        g.DrawLine(pen,5,9,5,13);
                        g.DrawArc(pen,5,12,7,8,0,180);
                        g.DrawLine(pen,12,16,12,8);
                        g.DrawArc(pen,12,4,7,8,180,180);
                        g.DrawLine(pen,19,8,19,15);
                        g.DrawRectangle(pen,17,15,4,4);
                        break;
                    case Mark.Digital:
                        Theme.Outline(g,new RectangleF(3,3,18,18),3,color,1.65f);
                        Line(g,pen,6,14,9,14,9,10,15,10,15,14,18,14); break;
                    case Mark.Jack:
                        g.DrawEllipse(pen,3,3,18,18); g.DrawEllipse(pen,8,8,8,8); break;
                    case Mark.Bluetooth:
                        Line(g,pen,5,6,18,17,11,22,11,2,18,7,5,18); break;
                    case Mark.Check:
                        pen.Width=2.4f; Line(g,pen,4,12,9,17,20,6); break;
                    case Mark.More:
                        for (int i=0;i<3;i++) g.FillEllipse(brush,3.1f+i*7.2f,10.3f,3.4f,3.4f);
                        break;
                    case Mark.Refresh:
                        g.DrawArc(pen,3,3,18,18,200,125); g.DrawArc(pen,3,3,18,18,20,125);
                        Line(g,pen,20,3,20,7.5f,15.5f,7.5f); Line(g,pen,4,21,4,16.5f,8.5f,16.5f); break;
                    case Mark.Mixer:
                        for (int i=0;i<3;i++) {
                            int x=5+7*i,y=i==1 ? 8 : i==2 ? 14 : 16;
                            g.DrawLine(pen,x,3,x,y-3); g.DrawLine(pen,x,y+3,x,21);
                            g.DrawLine(pen,x-2,y,x+2,y);
                        }
                        break;
                    case Mark.Down: Line(g,pen,5,9,12,16,19,9); break;
                    case Mark.Right: Line(g,pen,9,5,16,12,9,19); break;
                    case Mark.History:
                        g.DrawArc(pen,3,3,18,18,-156,304); Line(g,pen,2.5f,4,2.5f,9,7.5f,9);
                        Line(g,pen,12,7,12,12,15.5f,14); break;
                    case Mark.Info:
                        g.DrawEllipse(pen,3,3,18,18); g.DrawLine(pen,12,11,12,16); g.FillEllipse(brush,11,6.5f,2,2); break;
                    case Mark.Phone:
                        Line(g,pen,3,5,6,2,10,7,8,10,10.5f,13.5f,14,16,17,14,22,18,19,21);
                        g.DrawBezier(pen,19,21,14,23,1,10,3,5); break;
                    case Mark.Settings:
                        for(int y=5;y<=19;y+=7) {
                            int x=y==12 ? 15 : 9;
                            g.DrawLine(pen,3,y,x-3,y); g.DrawLine(pen,x+3,y,21,y);
                            g.DrawEllipse(pen,x-2.5f,y-2.5f,5,5);
                        }
                        break;
                    case Mark.Power:
                        g.DrawArc(pen,3,3,18,18,-55,290); g.DrawLine(pen,12,2,12,11); break;
                }
            }
        } finally { g.Restore(saved); }
    }
}
