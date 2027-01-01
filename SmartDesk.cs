using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

internal static class LocalSettings
{
    public const string Run=@"Software\Microsoft\Windows\CurrentVersion\Run", Name="DeskAudioControl";
    public static string Get(string name) { return AppConfig.Store.Get(name); }
    public static void Put(string name,string value) { AppConfig.Store.Put(name,value); }
    public static bool Startup {
        get { using(var k=Registry.CurrentUser.OpenSubKey(Run)) return k!=null && k.GetValue(Name)!=null; }
        set { using(var k=Registry.CurrentUser.CreateSubKey(Run)) { if(value) k.SetValue(Name,"\""+Application.ExecutablePath+"\" --tray"); else k.DeleteValue(Name,false); } }
    }
    public static string Folder { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),Name); } }
    public static void Log(string message) { try { Directory.CreateDirectory(Folder); File.WriteAllText(Path.Combine(Folder,"session.txt"),DateTime.Now.ToString("s")+" "+message,Encoding.UTF8); } catch(IOException) {} catch(UnauthorizedAccessException) {} }
}

internal static class DeskIcon
{
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
    // Two offset fader caps survive at the taskbar's smallest size.
    internal static Bitmap Render(int size)
    {
        var image=new Bitmap(size,size,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using(var g=Graphics.FromImage(image))
        using(var plate=new SolidBrush(Color.FromArgb(255,119,70)))
        using(var ink=new SolidBrush(Color.FromArgb(40,42,41)))
        using(var cap=new SolidBrush(Color.FromArgb(252,249,236)))
        using(var path=new System.Drawing.Drawing2D.GraphicsPath()) {
            g.ScaleTransform(size/32f,size/32f);
            path.AddArc(0,0,14,14,180,90); path.AddArc(18,0,14,14,270,90);
            path.AddArc(18,18,14,14,0,90); path.AddArc(0,18,14,14,90,90); path.CloseFigure();
            g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.FillPath(plate,path);
            g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.None;
            for(int i=0;i<2;i++) {
                int x=i==0 ? 10 : 22,y=i==0 ? 10 : 20;
                g.FillRectangle(ink,x-2,6,4,20);
                g.FillRectangle(ink,x-5,y-2,10,7);
                g.FillRectangle(cap,x-5,y-2,10,5);
            }
        }
        return image;
    }
    public static Icon Create()
    {
        using (var bitmap=Render(32)) {
            var handle=bitmap.GetHicon();
            try { using(var icon=Icon.FromHandle(handle)) return (Icon)icon.Clone(); }
            finally { DestroyIcon(handle); }
        }
    }
}
internal static class Program
{
    [STAThread] static void Main(string[] args){
        if (args.Length < 2 || args[0] != "--updated")
        {
            EventWaitHandle handoff;
            if (EventWaitHandle.TryOpenExisting(UpdatePackage.Handoff,out handoff)) { handoff.Dispose(); return; }
        }
        bool hidden=args.Contains("--tray");
        bool first;
        using(var mutex=new Mutex(true,@"Local\DeskAudioControl.Panel",out first))
        using(var show=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\DeskAudioControl.Show")){
            if (args.Length>0 && args[0]=="--reset-usb-identity") {
                try {
                    if (!first) throw new InvalidOperationException("请先退出托盘中的 DeskAudio，再重置 USB 型号识别。");
                    int count=AppConfig.Store.ResetUsbIdentity(args.Length==2 ? args[1] : null);
                    MessageBox.Show(count==0 ? "该型号没有歧义记录。" : "已清除该型号的歧义记录。下次启动将按当前连接重新识别。",
                        "USB 型号识别",MessageBoxButtons.OK,MessageBoxIcon.Information);
                } catch (Exception e) {
                    Environment.ExitCode=1;
                    MessageBox.Show(e.Message,"USB 型号识别",MessageBoxButtons.OK,MessageBoxIcon.Error);
                }
                return;
            }
            if(!first){if(!hidden)show.Set();return;}
            Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
            try{using(var form=new AudioPanel(hidden,show)){
                if(!hidden)form.Open();
                form.BeginInvoke((Action)(() => UpdateInstall.Started(args)));
                Application.Run();
            }}
            catch(Exception e){LocalSettings.Log(e.ToString());if(!hidden)MessageBox.Show(e.Message,"桌面音频",MessageBoxButtons.OK,MessageBoxIcon.Error);}
        }
    }
}
