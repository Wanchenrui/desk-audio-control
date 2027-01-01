using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// Coordinates are physical pixels. Each top-level HWND has its own scale,
// so a tray flyout on a second display cannot resize the main panel's type.
internal class DpiWindow : Form
{
    const int DpiChangedMessage=0x02E0;
    [StructLayout(LayoutKind.Sequential)]
    struct Edges { internal int Left,Top,Right,Bottom; }

    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(Point point,uint fallback);
    [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr monitor,int type,out uint x,out uint y);
    internal float UiScale { get; private set; }
    bool changingScale;

    internal DpiWindow() : this(Screen.FromPoint(Cursor.Position)) { }
    internal DpiWindow(Control owner)
    {
        UiScale=owner==null ? ScaleAt(Screen.FromPoint(Cursor.Position)) : Theme.K(owner);
    }
    internal DpiWindow(Screen screen) { UiScale=ScaleAt(screen); }

    // Used only before a handle exists. Once created, the window DPI and
    // WM_DPICHANGED take precedence over this monitor estimate.
    internal static float ScaleAt(Screen screen)
    {
        if (Theme.PreviewScale>0) return Theme.PreviewScale;
        try {
            var area=screen.Bounds;
            var monitor=MonitorFromPoint(new Point(area.Left+area.Width/2,area.Top+area.Height/2),2);
            uint x,y;
            if (monitor!=IntPtr.Zero && GetDpiForMonitor(monitor,0,out x,out y)==0 && x>=96)
                return x/96f;
        } catch(DllNotFoundException) { }
          catch(EntryPointNotFoundException) { }
        return Theme.SystemScale;
    }
    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        if (Theme.PreviewScale>0 || IsDisposed || !IsHandleCreated) return;
        try {
            uint dpi=GetDpiForWindow(Handle);
            if (dpi<96 || Math.Abs(UiScale-dpi/96f)<.001f) return;
            float ratio=dpi/96f/UiScale;
            var target=new Size((int)Math.Round(Width*ratio),(int)Math.Round(Height*ratio));
            var rect=new Rectangle(Left+(Width-target.Width)/2,Top+(Height-target.Height)/2,target.Width,target.Height);
            ChangeScale(dpi,rect);
        } catch(EntryPointNotFoundException) { }
    }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg==DpiChangedMessage && m.LParam!=IntPtr.Zero && UiScale>0) {
            if (Theme.PreviewScale<=0) {
                var r=(Edges)Marshal.PtrToStructure(m.LParam,typeof(Edges));
                ChangeScale((uint)(m.WParam.ToInt64() & 0xffff),Rectangle.FromLTRB(r.Left,r.Top,r.Right,r.Bottom));
            }
            m.Result=IntPtr.Zero;
            return;
        }
        base.WndProc(ref m);
    }

    void ChangeScale(uint dpi,Rectangle rect)
    {
        if (changingScale || dpi<96 || rect.Width<=0 || rect.Height<=0) return;
        float old=UiScale,next=dpi/96f;
        if (Math.Abs(next-old)<.001f) return;
        changingScale=true;
        SuspendLayout();
        try {
            UiScale=next;
            ScaleWindow(next/old,rect);
        } finally {
            ResumeLayout(true);
            changingScale=false;
            Invalidate(true);
        }
    }
    internal static Rectangle FitArea(Rectangle rect)
    {
        var area=Screen.FromRectangle(rect).WorkingArea;
        rect.Width=Math.Min(area.Width,rect.Width); rect.Height=Math.Min(area.Height,rect.Height);
        rect.X=Math.Max(area.Left,Math.Min(area.Right-rect.Width,rect.X));
        rect.Y=Math.Max(area.Top,Math.Min(area.Bottom-rect.Height,rect.Y));
        return rect;
    }
    protected virtual void ScaleWindow(float ratio,Rectangle rect)
    {
        // Fixed dialogs use a proportional layout. Resizable views refresh
        // their bounds as usual when the suggested window rect is applied.
        var factor=new SizeF(ratio,ratio);
        if (MinimumSize!=Size.Empty)
            MinimumSize=new Size((int)Math.Round(MinimumSize.Width*ratio),(int)Math.Round(MinimumSize.Height*ratio));
        foreach(Control child in Controls) child.Scale(factor);
        Font=Theme.Face(this,9.5f);
        AdjustNative(this,ratio);
        Bounds=FitArea(rect);
    }
    static void AdjustNative(Control parent,float ratio)
    {
        foreach(Control child in parent.Controls) {
            var table=child as DetailTable;
            if (table!=null) table.RescaleRows(ratio);
            var list=child as ListBox;
            if (list!=null && list.DrawMode!=DrawMode.Normal) list.ItemHeight=Theme.Px(child,30);
            if (child is TextBox || child is ComboBox) child.Font=Theme.Face(child,10f);
            if (child.HasChildren) AdjustNative(child,ratio);
        }
    }
}
