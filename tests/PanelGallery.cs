using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// Public screenshots use real controls and a fixed inventory. Never put the
// machine's endpoint names, profile, history or update credentials in git.
internal sealed partial class AudioPanel
{
    internal sealed class GalleryAudio : ReplayAudio
    {
        public GalleryAudio()
        {
            Roles=new[]{"dac","dac","chat"};
            MicRoles=Three("mic");
            Levels["dac"]=38;
            Levels["mic"]=72;
        }

        static SmartGroup Device(string key,string name,string kind,int form,int flow=0)
        {
            var group=new SmartGroup { Key=key,Name=name,Kind=kind,Virtual=kind=="虚拟" };
            var item=new AudioItem { Id=key,Name=name,Flow=flow,State=1,Channels=flow==0 ? 2 : 1,
                MixRate=48000,JackConnected=true,ParentPresent=true,LinkConnected=true };
            group.Forms[key]=form;
            (flow==0 ? group.Outputs : group.Inputs).Add(item);
            return group;
        }
        public override List<SmartGroup> Scan()
        {
            return new List<SmartGroup> {
                Device("dac","Sennheiser HD 600","USB",3),
                Device("speakers","桌面音箱","USB",1),
                Device("wireless","WH-1000XM4","Bluetooth",3),
                Device("line","Realtek Digital Output","板载音频",8),
                Device("display","DELL U2723QE","显示器音频",9),
                Device("chat","SteelSeries Sonar - Chat","虚拟",1),
                Device("game","SteelSeries Sonar - Gaming","虚拟",1),
                Device("cable","CABLE Input","虚拟",1),
                Device("mic","Shure MV7","USB",4,1),
                Device("front","前置麦克风","板载音频",4,1),
                Device("rec","CABLE Output","虚拟",4,1)
            };
        }
        public override List<AudioItem> Inactive(int direction,Action incomplete)
        {
            string[] names=direction==0 ? new[]{"HDMI 音频","蓝牙耳机","客厅电视"} :
                new[]{"立体声混音","蓝牙耳机 · 免提","线路输入"};
            return names.Select((name,i)=>new AudioItem {
                Id="off-"+direction+"-"+i,Name=name,State=i==0 ? 2 : 8,Flow=direction
            }).ToList();
        }
        public override int Level(string id) { return Levels.ContainsKey(id) ? Levels[id] : 26; }
        public override float Meter(AudioCore.PeakMeter m,string id) { return id=="dac" ? .14f : .025f; }
        public override void SetLevel(string id,int value) { throw new InvalidOperationException("Gallery is read-only"); }
        public override void SetMuted(string id,bool value) { throw new InvalidOperationException("Gallery is read-only"); }
        public override void RouteOutputs(string[] targets,string[] expected) { throw new InvalidOperationException("Gallery is read-only"); }
        public override void RouteInputs(string[] targets,string[] expected) { throw new InvalidOperationException("Gallery is read-only"); }
    }

    [DllImport("user32.dll",EntryPoint="PrintWindow")]
    static extern bool PrintGalleryWindow(IntPtr hwnd,IntPtr hdc,uint flags);

    static void GalleryCapture(Form form,string folder,string name)
    {
        form.Refresh();
        using(var bmp=new Bitmap(form.ClientSize.Width,form.ClientSize.Height)) {
            using(var g=Graphics.FromImage(bmp)) {
                var dc=g.GetHdc();
                try {
                    if (!PrintGalleryWindow(form.Handle,dc,1)) throw new Exception("Capture failed: "+name);
                } finally { g.ReleaseHdc(dc); }
            }
            bmp.Save(Path.Combine(folder,name+".png"),System.Drawing.Imaging.ImageFormat.Png);
        }
    }
    internal void Gallery(string folder)
    {
        if (!(audio is GalleryAudio) || LocalSettings.Get("AutomaticUpdates")!="0")
            throw new Exception("Public screenshots require an isolated test profile");
        Open();
        WaitFor(()=>hasSnapshot && !readingLevels && !gate.Running);
        hotOut=hotMic=true; undoKey=Keys.F9; UpdateShortcuts();
        preferNew=true; autoRoute.Set(true); RefreshSmartSettings(); UpdateSummary(); SetStatus(hint,Tone.Muted);
        ClientSize=new Size(P(976),P(664));
        LayoutAll();
        WaitFor(()=>!readingLevels && volume[0].Enabled && volume[1].Enabled);
        if (incomplete || lists[0].Count!=8 || lists[1].Count!=3 || !ButtonAt(0,"dac").Selected ||
            !ButtonAt(1,"mic").Selected || !calls[0].Text.Contains("Chat") || lists.Any(list=>list.VerticalScroll.Visible))
            throw new Exception("Incomplete example or clipped endpoints");
        long start=clock.ElapsedMilliseconds;
        WaitFor(()=>clock.ElapsedMilliseconds>start+500);
        GalleryCapture(this,folder,"devices");
        ShowQuick();
        WaitFor(()=>quick!=null && quick.Visible && !readingLevels);
        GalleryCapture(quick,folder,"tray");
        quick.Close();
        rail.Index=1; startup.Set(false); LayoutAll(); GalleryCapture(this,folder,"settings");
        ClientSize=new Size(P(976),P(720));
        rail.Index=TunePageIndex;
        SelectTuneTab(2);
        WaitFor(()=>presets!=null && TuneOut!=null);
        modelBox.SelectedItem=presets.First(p=>p.Model=="Sennheiser HD 600");
        LayoutAll();
        if (eqPlan==null || !filterList.Visible || !eqPlot.Visible || TuneOut.Port.Id!="dac" ||
            filterList.Height<filterList.Wanted(10))
            throw new Exception("EQ example did not load");
        GalleryCapture(this,folder,"equalizer");
        rail.Index=0; LayoutAll();
        bool ready=false;
        using(var tick=new System.Windows.Forms.Timer {Interval=160}){
            tick.Tick+=delegate {
                var dialog=Application.OpenForms.Cast<Form>().FirstOrDefault(f=>f.Text=="查找设备");
                if (dialog==null) return;
                var list=dialog.Controls.OfType<DetailTable>().Single();
                if (list.Items.Count!=6 && clock.ElapsedMilliseconds-start<5500) return;
                tick.Stop();
                ready=list.Items.Count==6;
                if (ready) GalleryCapture(dialog,folder,"missing");
                dialog.Close();
            };
            tick.Start(); FindMissingDevices();
        }
        if (!ready) throw new Exception("Missing device examples did not load");
        Console.WriteLine("Gallery: verified isolated panel, tray, settings, headphone curve and inactive endpoints.");
    }
}
