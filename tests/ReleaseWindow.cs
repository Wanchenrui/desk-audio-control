using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

// Drive the actual WinForms update page on a fresh Windows runner. Never send global keystrokes.
public sealed class ReleaseWindow
{
    [StructLayout(LayoutKind.Sequential)]
    struct Rect { public int Left,Top,Right,Bottom; }
    delegate bool Visitor(IntPtr handle, IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent,Visitor visitor,IntPtr data);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr handle,out Rect bounds);
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr handle);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr handle);
    [DllImport("user32.dll")] static extern IntPtr GetParent(IntPtr handle);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr handle,out uint pid);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr handle,uint message,IntPtr key,IntPtr flags);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    static extern IntPtr SendMessageTimeout(IntPtr handle,uint message,IntPtr size,StringBuilder buffer,int flags,int ms,out IntPtr result);

    readonly Process process;
    readonly IntPtr panel;

    bool Owns(IntPtr handle)
    {
        uint pid;
        return !process.HasExited && GetWindowThreadProcessId(handle,out pid)!=0 && pid==process.Id;
    }
    List<IntPtr> Children()
    {
        var items=new List<IntPtr>();
        if (!Owns(panel)) throw new InvalidOperationException("DeskAudio window closed unexpectedly");
        EnumChildWindows(panel,(h,data)=>{
            if (IsWindowVisible(h) && Owns(h)) items.Add(h);
            return true;
        },IntPtr.Zero);
        return items;
    }
    static string Caption(IntPtr h)
    {
        var text=new StringBuilder(512);
        IntPtr result;
        if (SendMessageTimeout(h,13,new IntPtr(text.Capacity),text,2,1500,out result)==IntPtr.Zero)
            return "";
        return text.ToString();
    }
    void Press(IntPtr control,int key)
    {
        if (!Owns(control) || !IsWindowEnabled(control) ||
            !PostMessage(control,0x100,new IntPtr(key),new IntPtr(1)) ||
            !PostMessage(control,0x101,new IntPtr(key),new IntPtr(unchecked((int)0xc0000001))))
            throw new InvalidOperationException("DeskAudio control unavailable");
    }
    public ReleaseWindow(Process process)
    {
        this.process=process;
        var wait=Stopwatch.StartNew();
        do {
            if (process.HasExited) throw new InvalidOperationException("DeskAudio exited before opening");
            process.Refresh();
            panel=process.MainWindowHandle;
            if (panel!=IntPtr.Zero && Caption(panel)=="桌面音频") break;
            Thread.Sleep(100);
        } while (wait.Elapsed.TotalSeconds<20);
        if (panel==IntPtr.Zero || Caption(panel)!="桌面音频") throw new TimeoutException("No DeskAudio panel");
        // v1.8 exposes the update tab as its own accessible button.
        foreach (var child in Children()) if (Caption(child)=="更新" && IsWindowEnabled(child)) { Press(child,32); return; }
        Rect main;
        if (!GetWindowRect(panel,out main)) throw new InvalidOperationException("Missing window bounds");
        foreach (var h in Children()) {
            Rect r;
            if (GetParent(h)!=panel || !GetWindowRect(h,out r) || r.Left-main.Left>45 ||
                r.Bottom-r.Top<(main.Bottom-main.Top)*0.7 || r.Right-r.Left<110) continue;
            // Updates is the last tab on both three- and four-tab releases.
            for (int i=0;i<3;i++) Press(h,40);
            return;
        }
        throw new InvalidOperationException("Navigation rail unavailable");
    }

    public void WaitFor(string label,bool activate)
    {
        var timer=Stopwatch.StartNew();
        var visible=new List<string>();
        do {
            visible.Clear();
            foreach(var h in Children()) {
                var text=Caption(h);
                if (text.Length>0) visible.Add(text);
                if (text!=label || (activate && !IsWindowEnabled(h))) continue;
                if (activate) Press(h,32);
                Console.WriteLine((activate ? "Activate " : "Found ")+label);
                return;
            }
            Thread.Sleep(180);
        } while(timer.Elapsed.TotalSeconds<35);
        throw new TimeoutException("Expected "+label+". Update page: "+String.Join(" | ",visible));
    }
}
